using System.Collections.Concurrent;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Pipeline;

namespace BioSignal.Api.Network;

/// <summary>Sensörlerin paketleri gönderdiği taşıma katmanı.</summary>
public interface IPacketTransport
{
    void Send(SensorPacket packet);
}

/// <summary>Ağ koşulları — değişmez kayıt; tek referans değişimiyle atomik güncellenir.</summary>
public sealed record NetworkConditions
{
    public double BaseLatencyMs { get; init; }
    public double JitterMs { get; init; }
    public double PacketLossPercent { get; init; }
    public double ReorderPercent { get; init; }

    /// <summary>Tüm koğuşta dakikada beklenen kendiliğinden bağlantı kopması sayısı.</summary>
    public double OutagesPerMinute { get; init; }

    public double OutageDurationMs { get; init; } = 5000;

    public static readonly NetworkConditions Ideal = new();

    public IEnumerable<string> Validate()
    {
        if (BaseLatencyMs is < 0 or > 10_000) yield return "Temel gecikme 0–10000 ms olmalı.";
        if (JitterMs is < 0 or > 5_000) yield return "Jitter 0–5000 ms olmalı.";
        if (PacketLossPercent is < 0 or > 100) yield return "Paket kaybı %0–100 olmalı.";
        if (ReorderPercent is < 0 or > 100) yield return "Sırasız teslim oranı %0–100 olmalı.";
        if (OutagesPerMinute is < 0 or > 120) yield return "Kopma sıklığı 0–120 /dk olmalı.";
        if (OutageDurationMs is < 500 or > 120_000) yield return "Kopma süresi 500–120000 ms olmalı.";
    }
}

public enum LinkStatus { Connected, Outage, ManualDisconnect }

/// <summary>Sensör başına sanal bağlantı durumu.</summary>
public sealed class LinkState
{
    private long _outageUntilTicks;   // double ms × 1000 (atomik okunabilsin diye long)
    private long _sent, _dropped;

    public LinkState(int sensorId, string key, int patientId)
    {
        SensorId = sensorId;
        SensorKey = key;
        PatientId = patientId;
    }

    public int SensorId { get; }
    public string SensorKey { get; }
    public int PatientId { get; }
    public volatile bool ManualDisconnect;

    public double OutageUntilMs
    {
        get => Interlocked.Read(ref _outageUntilTicks) / 1000.0;
        set => Interlocked.Exchange(ref _outageUntilTicks, (long)(value * 1000));
    }

    public long SentCount => Interlocked.Read(ref _sent);
    public long DroppedCount => Interlocked.Read(ref _dropped);
    internal void CountSent() => Interlocked.Increment(ref _sent);
    internal void CountDropped() => Interlocked.Increment(ref _dropped);

    public LinkStatus Status(double nowMs) =>
        ManualDisconnect ? LinkStatus.ManualDisconnect : nowMs < OutageUntilMs ? LinkStatus.Outage : LinkStatus.Connected;
}

/// <summary>
/// Ağ arıza simülatörü: gecikme, jitter, paket kaybı, sırasız teslim ve bağlantı kopması.
/// <para>
/// Gecikmeli paketler, teslim zamanına göre sıralı bir <see cref="PriorityQueue{TElement,TPriority}"/>
/// (min-heap) içinde bekler. Tek bir teslim döngüsü (BackgroundService) zamanı gelen paketleri
/// alım kanalına yazar. Jitter yüksekse paketler doğal olarak sırasız ulaşır; ayrıca belirli
/// bir oranda pakete ek gecikme verilerek sırasız teslim zorlanabilir.
/// </para>
/// Gönderim tarafı (<see cref="Send"/>) birçok sensör görevinden eşzamanlı çağrılır;
/// heap kısa süreli bir kilitle korunur, sayaçlar atomiktir.
/// </summary>
public sealed class NetworkFaultSimulator : BackgroundService, IPacketTransport
{
    private readonly IngestChannel _ingest;
    private readonly PipelineMetrics _metrics;
    private readonly IClock _clock;
    private readonly ILogger<NetworkFaultSimulator> _logger;
    private readonly PriorityQueue<SensorPacket, double> _inFlight = new();
    private readonly object _queueGate = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly ConcurrentDictionary<int, LinkState> _links = new();
    private volatile NetworkConditions _conditions = NetworkConditions.Ideal;
    private volatile string _preset = "ideal";

    public NetworkFaultSimulator(IngestChannel ingest, PipelineMetrics metrics, IClock clock, ILogger<NetworkFaultSimulator> logger)
    {
        _ingest = ingest;
        _metrics = metrics;
        _clock = clock;
        _logger = logger;
    }

    public NetworkConditions Conditions => _conditions;
    public string Preset => _preset;

    public int InFlight
    {
        get { lock (_queueGate) return _inFlight.Count; }
    }

    public void SetConditions(NetworkConditions conditions, string preset = "custom")
    {
        _conditions = conditions;
        _preset = preset;
        _logger.LogInformation("Ağ koşulları güncellendi ({Preset}): {@Conditions}", preset, conditions);
    }

    public LinkState RegisterLink(int sensorId, string key, int patientId) =>
        _links.GetOrAdd(sensorId, _ => new LinkState(sensorId, key, patientId));

    public void ForgetLink(int sensorId) => _links.TryRemove(sensorId, out _);

    public LinkState? GetLink(int sensorId) => _links.TryGetValue(sensorId, out var l) ? l : null;

    /// <summary>Bağlantıların anlık kopyası (ConcurrentDictionary.Values bir anlık görüntü döndürür).</summary>
    public ICollection<LinkState> Links => _links.Values;

    public bool SetManualDisconnect(int sensorId, bool disconnected)
    {
        if (!_links.TryGetValue(sensorId, out var link)) return false;
        link.ManualDisconnect = disconnected;
        return true;
    }

    /// <summary>Tüm el ile koparmaları ve devam eden kesintileri temizler.</summary>
    public void ReconnectAll()
    {
        foreach (var l in _links.Values)
        {
            l.ManualDisconnect = false;
            l.OutageUntilMs = 0;
        }
    }

    /// <summary>Sensör görevlerinden çağrılır — asla bloklamaz.</summary>
    public void Send(SensorPacket packet)
    {
        _metrics.Sent();
        var now = _clock.NowMs;
        var link = _links.GetOrAdd(packet.SensorId, _ => new LinkState(packet.SensorId, packet.SensorKey, packet.PatientId));
        link.CountSent();

        if (link.ManualDisconnect || now < link.OutageUntilMs)
        {
            link.CountDropped();
            _metrics.DisconnectedDrop();
            packet.Release();
            return;
        }

        var c = _conditions;
        if (c.PacketLossPercent > 0 && Random.Shared.NextDouble() * 100 < c.PacketLossPercent)
        {
            link.CountDropped();
            _metrics.NetworkLost();
            packet.Release();
            return;
        }

        var delay = c.BaseLatencyMs;
        if (c.JitterMs > 0) delay += Random.Shared.NextDouble() * c.JitterMs;
        if (c.ReorderPercent > 0 && Random.Shared.NextDouble() * 100 < c.ReorderPercent)
        {
            // Paketi, aynı sensörün sonraki birkaç paketinin arkasına düşecek kadar beklet.
            delay += 60 + Random.Shared.NextDouble() * 200;
            _metrics.ReorderInjected();
        }

        if (delay < 0.5)
        {
            Deliver(packet, now);
            return;
        }

        bool wasEmpty;
        lock (_queueGate)
        {
            wasEmpty = _inFlight.Count == 0;
            _inFlight.Enqueue(packet, now + delay);
        }
        if (wasEmpty) Signal();
    }

    private void Deliver(SensorPacket packet, double now)
    {
        packet.ReceivedAtMs = now;
        _metrics.Delivered();
        // DropOldest modunda TryWrite yalnızca kanal tamamlanmışsa false döner.
        if (!_ingest.Writer.TryWrite(packet)) packet.Release();
    }

    private void Signal()
    {
        if (_signal.CurrentCount > 0) return;
        try { _signal.Release(); } catch (SemaphoreFullException) { /* zaten sinyalli */ }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var due = new List<SensorPacket>(256);
        var nextOutageCheck = _clock.NowMs;

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = _clock.NowMs;
            double nextDue = double.MaxValue;

            lock (_queueGate)
            {
                while (_inFlight.TryPeek(out _, out var at) && at <= now)
                    due.Add(_inFlight.Dequeue());
                if (_inFlight.TryPeek(out _, out var nextAt)) nextDue = nextAt;
            }

            foreach (var p in due) Deliver(p, now);
            due.Clear();

            if (now >= nextOutageCheck)
            {
                ScheduleRandomOutages(now);
                nextOutageCheck = now + 1000;
            }

            try
            {
                if (nextDue == double.MaxValue)
                    await _signal.WaitAsync(250, stoppingToken);
                else
                {
                    // Windows zamanlayıcı çözünürlüğü ~15,6 ms; 1 ms beklemek pratikte bir "tick" sürer.
                    var wait = (int)Math.Clamp(nextDue - _clock.NowMs, 1, 50);
                    await _signal.WaitAsync(wait, stoppingToken);
                }
            }
            catch (OperationCanceledException) { break; }
        }

        // Kapanış: bekleyen paketleri havuza iade et.
        lock (_queueGate)
        {
            while (_inFlight.TryDequeue(out var p, out _)) p.Release();
        }
    }

    /// <summary>Her saniye, koğuş genelindeki kopma sıklığına göre rastgele sensör kesintileri başlatır.</summary>
    private void ScheduleRandomOutages(double now)
    {
        var c = _conditions;
        if (c.OutagesPerMinute <= 0 || _links.IsEmpty) return;
        var perLinkPerSecond = c.OutagesPerMinute / 60.0 / _links.Count;
        foreach (var link in _links.Values)
        {
            if (link.ManualDisconnect || now < link.OutageUntilMs) continue;
            if (Random.Shared.NextDouble() < perLinkPerSecond)
                link.OutageUntilMs = now + c.OutageDurationMs * (0.6 + Random.Shared.NextDouble() * 0.8);
        }
    }

    public static IReadOnlyDictionary<string, NetworkConditions> Presets { get; } = new Dictionary<string, NetworkConditions>
    {
        ["ideal"] = NetworkConditions.Ideal,
        ["hospital-wifi"] = new() { BaseLatencyMs = 40, JitterMs = 60, PacketLossPercent = 1, ReorderPercent = 2 },
        ["congested"] = new() { BaseLatencyMs = 250, JitterMs = 400, PacketLossPercent = 6, ReorderPercent = 8, OutagesPerMinute = 2 },
        ["unstable"] = new() { BaseLatencyMs = 700, JitterMs = 900, PacketLossPercent = 18, ReorderPercent = 15, OutagesPerMinute = 6, OutageDurationMs = 6000 },
        ["satellite"] = new() { BaseLatencyMs = 1400, JitterMs = 150, PacketLossPercent = 2 },
    };
}
