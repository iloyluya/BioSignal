using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Services;
using BioSignal.Api.Simulation;
using BioSignal.Api.State;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Realtime;

public sealed record EcgChunkDto(long I, float[] V);

public sealed record EcgStreamDto(int P, IReadOnlyList<EcgChunkDto> C);

/// <summary>EKG çerçevesi: <c>fs</c> örnekleme hızı, her parça <c>i</c> (mutlak örnek indeksi) ile başlar.</summary>
public sealed record EcgFrameDto(double T, int Fs, IReadOnlyList<EcgStreamDto> S);

/// <summary>
/// Canlı yayın servisi. İki bağımsız periyodik döngü çalıştırır:
/// <list type="bullet">
/// <item><b>EKG (100 ms):</b> Hastaların bekleyen EKG parçaları alınır. Genel bakışa 2:1 seyreltilmiş
/// (125 Hz) akış, detay ekranını izleyenlere tam 250 Hz akış gönderilir. Mutlak örnek indeksi
/// sayesinde istemci kayıp paketleri boşluk olarak çizer, geç gelen parçaları doğru yere yerleştirir.</item>
/// <item><b>Yaşamsal değerler (500 ms):</b> Tüm hastaların özet durumu.</item>
/// </list>
/// Yayın, işleme hattından tamamen ayrıdır: istemci yavaşsa ya da hiç yoksa sensör işleme etkilenmez.
/// </summary>
public sealed class LiveBroadcaster : BackgroundService
{
    private readonly IHubContext<MonitorHub> _hub;
    private readonly LiveStateStore _live;
    private readonly LiveViewBuilder _view;
    private readonly WatchRegistry _watch;
    private readonly PipelineMetrics _metrics;
    private readonly IClock _clock;
    private readonly SimulationOptions _options;
    private readonly ILogger<LiveBroadcaster> _logger;
    private int _rosterDirty;

    public LiveBroadcaster(IHubContext<MonitorHub> hub, LiveStateStore live, LiveViewBuilder view, WatchRegistry watch,
        SensorEngine engine, PipelineMetrics metrics, IClock clock, IOptions<SimulationOptions> options, ILogger<LiveBroadcaster> logger)
    {
        _hub = hub;
        _live = live;
        _view = view;
        _watch = watch;
        _metrics = metrics;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
        engine.RosterChanged += () => Interlocked.Exchange(ref _rosterDirty, 1);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(EcgLoopAsync(stoppingToken), VitalsLoopAsync(stoppingToken));

    private async Task EcgLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(20, _options.EcgBroadcastIntervalMs)));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await BroadcastEcgAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "EKG yayını başarısız");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task VitalsLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(100, _options.VitalsBroadcastIntervalMs)));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await _hub.Clients.All.SendAsync("vitals", _view.BuildAll(), ct);
                    var sent = 1;
                    if (Interlocked.Exchange(ref _rosterDirty, 0) == 1)
                    {
                        await _hub.Clients.All.SendAsync("roster", _clock.NowMs, ct);
                        sent++;
                    }
                    _metrics.BroadcastMessages(sent);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Yaşamsal değer yayını başarısız");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task BroadcastEcgAsync(CancellationToken ct)
    {
        var now = _clock.NowMs;
        var watched = _watch.WatchedPatients();
        var overview = new List<EcgStreamDto>(_live.Count);
        var sends = new List<Task>();

        foreach (var patient in _live.Patients)
        {
            var chunks = patient.DrainEcg();
            if (chunks is null) continue;

            overview.Add(new EcgStreamDto(patient.PatientId, chunks.Select(Decimate).Where(c => c.V.Length > 0).ToList()));

            if (watched.Contains(patient.PatientId))
            {
                var full = chunks.Select(c => new EcgChunkDto(c.FirstIndex, Quantize(c.Samples))).ToList();
                var frame = new EcgFrameDto(now, 250, new[] { new EcgStreamDto(patient.PatientId, full) });
                sends.Add(_hub.Clients.Group(MonitorHub.PatientGroup(patient.PatientId)).SendAsync("ecgDetail", frame, ct));
            }
        }

        if (overview.Count > 0)
            sends.Add(_hub.Clients.All.SendAsync("ecg", new EcgFrameDto(now, 125, overview), ct));

        await Task.WhenAll(sends);
        _metrics.BroadcastMessages(sends.Count);
    }

    /// <summary>
    /// 250 Hz → 125 Hz seyreltme. Mutlak indeksi çift olan örnekler alınır; böylece ardışık
    /// çerçeveler arasında faz kayması olmaz. Yeni indeks = eski indeks / 2.
    /// </summary>
    internal static EcgChunkDto Decimate(EcgChunk c)
    {
        var start = c.FirstIndex % 2 == 0 ? 0 : 1;
        var n = (c.Samples.Length - start + 1) / 2;
        var v = new float[Math.Max(0, n)];
        for (var k = 0; k < v.Length; k++) v[k] = Q(c.Samples[start + k * 2]);
        return new EcgChunkDto((c.FirstIndex + start) / 2, v);
    }

    /// <summary>3 ondalık basamak — JSON boyutunu yaklaşık yarıya indirir (0.123 vs 0.12345679).</summary>
    private static float[] Quantize(float[] s)
    {
        var v = new float[s.Length];
        for (var i = 0; i < s.Length; i++) v[i] = Q(s[i]);
        return v;
    }

    private static float Q(float x) => MathF.Round(x * 1000f) / 1000f;
}

/// <summary>Metrik örnekleyicisinin her saniyelik ölçümünü tüm istemcilere iletir.</summary>
public sealed class SignalRMetricsPublisher : IMetricsPublisher
{
    private readonly IHubContext<MonitorHub> _hub;
    private readonly PipelineMetrics _metrics;

    public SignalRMetricsPublisher(IHubContext<MonitorHub> hub, PipelineMetrics metrics)
    {
        _hub = hub;
        _metrics = metrics;
    }

    public async Task PublishAsync(PerformanceSnapshot snapshot, CancellationToken ct)
    {
        await _hub.Clients.All.SendAsync("metrics", snapshot, ct);
        _metrics.BroadcastMessages(1);
    }
}
