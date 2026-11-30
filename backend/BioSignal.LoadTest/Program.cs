using System.Globalization;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;
using BioSignal.Api.Pipeline;
using BioSignal.Api.Simulation;
using BioSignal.Api.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// BioSignal yük testi — web sunucusu ve veritabanı olmadan GERÇEK boru hattını çalıştırır:
// sanal sensörler → ağ simülatörü → sınırlı kanal → bölümlenmiş işleyiciler → canlı durum/uyarılar.
//
// Kullanım:
//   dotnet run -c Release --project backend/BioSignal.LoadTest -- --patients 50 --seconds 20
//   ... --latency 200 --jitter 300 --loss 5 --reorder 5 --load-us 1500 --capacity 4096 --partitions 4

var opts = LoadTestOptions.Parse(args);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

var builder = Host.CreateApplicationBuilder();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.Configure<SimulationOptions>(o =>
{
    o.IngestChannelCapacity = opts.Capacity;
    o.ProcessingPartitions = opts.Partitions;
});
var printer = new ConsolePublisher();
builder.Services.AddSingleton<IMetricsPublisher>(printer);
builder.Services.AddBioSignalCore();
builder.Services.AddBioSignalHostedPipeline();
using var host = builder.Build();

var network = host.Services.GetRequiredService<NetworkFaultSimulator>();
network.SetConditions(new NetworkConditions
{
    BaseLatencyMs = opts.Latency, JitterMs = opts.Jitter, PacketLossPercent = opts.Loss, ReorderPercent = opts.Reorder,
});
host.Services.GetRequiredService<ProcessingLoad>().Microseconds = opts.LoadUs;

await host.StartAsync();

Console.WriteLine($"BioSignal yük testi — {opts.Patients} hasta × 5 sensör, {opts.Seconds} sn, " +
                  $"kanal {opts.Capacity}, bölüm {opts.Partitions}, gecikme {opts.Latency}±{opts.Jitter} ms, kayıp %{opts.Loss}, " +
                  $"sırasız %{opts.Reorder}, yapay yük {opts.LoadUs} µs/paket, {Environment.ProcessorCount} çekirdek");
Console.WriteLine(ConsolePublisher.Header);

var clock = host.Services.GetRequiredService<IClock>();
var live = host.Services.GetRequiredService<LiveStateStore>();
var metrics = host.Services.GetRequiredService<PipelineMetrics>();
using var cts = new CancellationTokenSource();
var sims = new List<PatientSimulation>();
for (var i = 1; i <= opts.Patients; i++)
{
    var d = new PatientDescriptor(i, $"LT-{i:000}", $"Yük {i}", $"L{i}", "Yük testi", 50, (PatientScenario)(i % 6),
        SensorCatalog.All.Select((t, k) => new SensorDescriptor(i * 10 + k, $"{SensorCatalog.Prefix(t)}-LT{i:000}", t,
            SensorCatalog.DefaultIntervalMs(t), true)).ToList());
    live.Register(d, clock.NowMs);
    var sim = new PatientSimulation(d, network, clock, metrics, cts.Token);
    sim.Start();
    sims.Add(sim);
}

await Task.Delay(TimeSpan.FromSeconds(opts.Seconds));
await Task.WhenAll(sims.Select(s => s.DisposeAsync().AsTask()));
await Task.Delay(1500);   // uçuştaki paketlerin boşalması
await host.StopAsync();

printer.PrintSummary(metrics.Read());
return 0;

internal sealed record LoadTestOptions(int Patients, int Seconds, double Latency, double Jitter, double Loss, double Reorder,
    int LoadUs, int Capacity, int Partitions)
{
    public static LoadTestOptions Parse(string[] args)
    {
        string? Get(string name)
        {
            var i = Array.IndexOf(args, "--" + name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        double D(string n, double def) => double.TryParse(Get(n), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;
        int I(string n, int def) => int.TryParse(Get(n), out var v) ? v : def;
        return new LoadTestOptions(
            Math.Clamp(I("patients", 50), 1, 500), Math.Clamp(I("seconds", 15), 2, 3600),
            D("latency", 0), D("jitter", 0), D("loss", 0), D("reorder", 0),
            I("load-us", 0), Math.Max(64, I("capacity", 4096)), Math.Clamp(I("partitions", 4), 1, 64));
    }
}

internal sealed class ConsolePublisher : IMetricsPublisher
{
    public const string Header =
        "  sn | üretilen/sn | işlenen/sn | kuyruk | ort.ms |  p95 ms |  p99 ms | işlem µs | düşen/sn | ağ kaybı/sn | sırasız/sn | CPU% | yığın MB | GC0 | thr";

    private readonly List<PerformanceSnapshot> _all = new();
    private int _tick;

    public Task PublishAsync(PerformanceSnapshot s, CancellationToken ct)
    {
        _tick++;
        _all.Add(s);
        Console.WriteLine($"{_tick,4} | {s.ProducedPerSec,11:N0} | {s.ProcessedPerSec,10:N0} | {s.QueueLength,6} | {s.AvgLatencyMs,6:F2} | {s.P95LatencyMs,7:F2} | {s.P99LatencyMs,7:F2} | {s.AvgProcessingUs,8:F1} | {s.DroppedPerSec,8:N0} | {s.NetworkLostPerSec,11:N0} | {s.OutOfOrderPerSec,10:N0} | {s.CpuPercent,4:F0} | {s.HeapMb,8:F1} | {s.Gen0Collections,3} | {s.ThreadPoolThreads,3}");
        return Task.CompletedTask;
    }

    public void PrintSummary(MetricsCounters c)
    {
        var steady = _all.Skip(2).Where(s => s.ProcessedPerSec > 0).ToList();
        Console.WriteLine();
        Console.WriteLine("ÖZET");
        Console.WriteLine($"  Üretilen paket       : {c.Produced:N0}");
        Console.WriteLine($"  İşlenen paket        : {c.Processed:N0}");
        Console.WriteLine($"  Ağda kaybolan        : {c.NetworkLost:N0}");
        Console.WriteLine($"  Kanal taşması (düşen): {c.IngestDropped:N0}");
        Console.WriteLine($"  Sırasız / kopya      : {c.Late:N0} / {c.Duplicates:N0}");
        Console.WriteLine($"  Geri basınç beklemesi: {c.BackPressureWaits:N0}");
        Console.WriteLine($"  İşleme hatası        : {c.ProcessingErrors:N0}");
        if (steady.Count > 0)
        {
            Console.WriteLine($"  Ortalama verim       : {steady.Average(s => s.ProcessedPerSec):N0} paket/sn");
            Console.WriteLine($"  Uçtan uca gecikme    : ort {steady.Average(s => s.AvgLatencyMs):F2} ms, en kötü p95 {steady.Max(s => s.P95LatencyMs):F2} ms, en kötü p99 {steady.Max(s => s.P99LatencyMs):F2} ms");
            Console.WriteLine($"  En yüksek kuyruk     : {steady.Max(s => s.QueueLength):N0}");
            Console.WriteLine($"  En yüksek yığın      : {steady.Max(s => s.HeapMb):F1} MB");
        }
    }
}
