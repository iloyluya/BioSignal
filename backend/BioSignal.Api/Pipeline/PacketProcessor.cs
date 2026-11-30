using System.Diagnostics;
using BioSignal.Api.Alerts;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.State;

namespace BioSignal.Api.Pipeline;

/// <summary>Veritabanına yazılacak tek bir ölçüm satırı (değer tipi — kanal içinde kopyalanır, GC yükü yok).</summary>
public readonly record struct ReadingRow(
    int PatientId,
    int SensorId,
    SensorType Type,
    float Value,
    long Sequence,
    double ProducedAtMs,
    double ReceivedAtMs,
    double ProcessedAtMs);

/// <summary>Ölçümlerin kalıcı depoya aktarıldığı hedef.</summary>
public interface IReadingSink
{
    void Enqueue(in ReadingRow row);
    int QueueLength { get; }
}

public sealed class NullReadingSink : IReadingSink
{
    private long _count;
    public long Count => Interlocked.Read(ref _count);
    public void Enqueue(in ReadingRow row) => Interlocked.Increment(ref _count);
    public int QueueLength => 0;
}

/// <summary>
/// Yapay işleme yükü — "her pakette X µs CPU işi" (ör. sinyal filtreleme) simülasyonu.
/// Tüketicileri yavaşlatarak kuyrukların dolmasını, geri basıncı (back-pressure) ve
/// DropOldest ile paket düşürmeyi canlı gözlemlemeyi sağlar.
/// </summary>
public sealed class ProcessingLoad
{
    private volatile int _microseconds;

    public int Microseconds
    {
        get => _microseconds;
        set => _microseconds = Math.Clamp(value, 0, 20_000);
    }

    public void Apply()
    {
        var us = _microseconds;
        if (us <= 0) return;
        var until = Stopwatch.GetTimestamp() + us * Stopwatch.Frequency / 1_000_000;
        // Meşgul bekleme: gerçek CPU işini taklit eder (Thread.Sleep çekirdeği boşa bırakırdı).
        while (Stopwatch.GetTimestamp() < until) Thread.SpinWait(30);
    }
}

public sealed record PacketTrace(
    long Seq,
    string SensorKey,
    int PatientId,
    SensorType Type,
    double ProducedAtMs,
    double ReceivedAtMs,
    double ProcessedAtMs,
    double LatencyMs,
    SequenceResult Order,
    long Gap,
    int Samples,
    float Value,
    int Partition);

/// <summary>Son işlenen paketlerin halka tamponu (Sensör Motoru sayfasındaki canlı paket akışı).</summary>
public sealed class PacketTap
{
    private const int Size = 256;
    private readonly PacketTrace?[] _ring = new PacketTrace?[Size];
    private long _next;
    private readonly object _gate = new();

    public void Record(PacketTrace t)
    {
        lock (_gate)
        {
            _ring[_next % Size] = t;
            _next++;
        }
    }

    public IReadOnlyList<PacketTrace> Latest(int limit)
    {
        lock (_gate)
        {
            var n = (int)Math.Min(Math.Min(limit, Size), _next);
            var list = new List<PacketTrace>(n);
            for (var i = 0; i < n; i++)
            {
                var t = _ring[(_next - 1 - i) % Size];
                if (t is not null) list.Add(t);
            }
            return list;
        }
    }
}

/// <summary>
/// Tek bir paketin işlenmesi: sıra denetimi, gecikme ölçümü, canlı durumun güncellenmesi,
/// uyarı değerlendirmesi ve kalıcı depolama kuyruğuna aktarım.
/// <para>
/// Aynı hastanın paketleri her zaman aynı bölüm görevinde, sırayla işlenir (bkz. <see cref="PacketDispatcher"/>).
/// Bu yüzden hasta başına durum için ağır senkronizasyon gerekmez; yalnızca okuyucularla paylaşılan
/// alanlar kısa kilitlerle korunur.
/// </para>
/// </summary>
public sealed class PacketProcessor
{
    private readonly LiveStateStore _live;
    private readonly AlertEngine _alerts;
    private readonly IReadingSink _sink;
    private readonly PipelineMetrics _metrics;
    private readonly PacketTap _tap;
    private readonly ProcessingLoad _load;
    private readonly IClock _clock;

    public PacketProcessor(LiveStateStore live, AlertEngine alerts, IReadingSink sink, PipelineMetrics metrics,
        PacketTap tap, ProcessingLoad load, IClock clock)
    {
        _live = live;
        _alerts = alerts;
        _sink = sink;
        _metrics = metrics;
        _tap = tap;
        _load = load;
        _clock = clock;
    }

    public void Process(SensorPacket p, int partition)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var patient = _live.Get(p.PatientId);
            var sensor = patient is null ? null
                : patient.Sensors.TryGetValue(p.SensorId, out var s) ? s : null;
            if (patient is null || sensor is null)
            {
                // Hasta/sensör kaldırılmış ama ağda hâlâ uçuşan paket.
                _metrics.Orphaned();
                return;
            }

            var now = _clock.NowMs;
            var latency = now - p.ProducedAtMs;
            var order = sensor.Observe(p.Sequence, p.ProducedAtMs, now, latency, out var gap);
            switch (order)
            {
                case SequenceResult.Gap: _metrics.GapPackets(gap); break;
                case SequenceResult.Late: _metrics.Late(); break;
                case SequenceResult.Duplicate: _metrics.Duplicate(); break;
                case SequenceResult.TooOld: _metrics.TooOld(); break;
            }

            _load.Apply();

            var fresh = order is SequenceResult.InOrder or SequenceResult.Gap;
            if (p.Type == SensorType.Ecg)
            {
                // Geç gelen EKG parçaları da yayınlanır: istemcideki jitter tamponu, henüz çalınmamış
                // örnek yuvalarını doldurabilir. R tepesi dedektörü ise yalnızca sıralı veri görür.
                if (order != SequenceResult.Duplicate && order != SequenceResult.TooOld)
                    patient.AppendEcg(p.FirstSampleIndex, p.SampleSpan, fresh);
            }
            else
            {
                if (fresh)
                {
                    patient.SetVital(p.Type, p.Value, p.ProducedAtMs);
                    _alerts.EvaluateVital(p.PatientId, p.Type, p.Value, now);
                }
                // Geç gelen ölçüm canlı değeri geri almaz ama geçmiş kaydı için yine de saklanır.
                if (order != SequenceResult.Duplicate)
                    _sink.Enqueue(new ReadingRow(p.PatientId, p.SensorId, p.Type, p.Value, p.Sequence, p.ProducedAtMs, p.ReceivedAtMs, now));
            }

            var done = _clock.NowMs;
            _metrics.Processed();
            _metrics.EndToEnd.Record(done - p.ProducedAtMs);
            _metrics.Pipeline.Record(done - p.ReceivedAtMs);
            _tap.Record(new PacketTrace(p.Sequence, p.SensorKey, p.PatientId, p.Type, p.ProducedAtMs, p.ReceivedAtMs, done,
                done - p.ProducedAtMs, order, gap, p.SampleCount, p.Value, partition));
        }
        finally
        {
            _metrics.Processing.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            p.Release();
        }
    }
}
