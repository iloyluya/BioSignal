using Xunit.Abstractions;
using System.Collections.Concurrent;
using BioSignal.Api.Domain;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;
using BioSignal.Api.Pipeline;
using BioSignal.Api.Simulation;

namespace BioSignal.Tests;

public class PipelineTests
{
    [Fact]
    public void IngestChannel_DropOldest_CountsAndReleasesDroppedPackets()
    {
        var metrics = new PipelineMetrics();
        var ingest = new IngestChannel(8, metrics);
        var d = TestPipeline.Patient(1, SensorType.HeartRate).Sensors[0];
        for (var i = 1; i <= 20; i++) Assert.True(ingest.Writer.TryWrite(TestPipeline.Vital(d, 1, i, 70, 0)));

        Assert.Equal(8, ingest.Count);
        Assert.Equal(12, metrics.Read().IngestDropped);
        // En eskiler düştü: kanalda kalan ilk paket 13 numaralı olmalı.
        Assert.True(ingest.Reader.TryRead(out var first));
        Assert.Equal(13, first!.Sequence);
    }

    [Fact]
    public async Task Dispatcher_PreservesPerPatientOrder_WhileProcessingInParallel()
    {
        await using var pipe = new TestPipeline(ingestCapacity: 100_000, partitions: 4);
        var patients = Enumerable.Range(1, 12).Select(i => TestPipeline.Patient(i, SensorType.HeartRate)).ToList();
        foreach (var p in patients) pipe.Live.Register(p, pipe.Clock.NowMs);
        await pipe.StartAsync();

        const int perSensor = 2000;
        // 12 eşzamanlı üretici, sıralı numaralarla yazar.
        await Task.WhenAll(patients.Select(p => Task.Run(() =>
        {
            var s = p.Sensors[0];
            for (var seq = 1; seq <= perSensor; seq++)
                pipe.Ingest.Writer.TryWrite(TestPipeline.Vital(s, p.Id, seq, 70, pipe.Clock.NowMs));
        })));

        await pipe.WaitUntilAsync(() => pipe.Metrics.Read().Processed == patients.Count * perSensor);
        var c = pipe.Metrics.Read();
        Assert.Equal(0, c.Late);           // bölümleme sayesinde hasta içi sıra korunur
        Assert.Equal(0, c.GapPackets);
        Assert.Equal(0, c.IngestDropped);
        Assert.Equal(0, c.ProcessingErrors);
        foreach (var p in patients)
            Assert.Equal(perSensor, p.Sensors.Sum(s => pipe.Live.Get(p.Id)!.Sensors[s.Id].Snapshot().HighestSequence));
    }

    [Fact]
    public async Task SlowConsumers_CauseBackPressure_ThenOldestPacketsAreDropped_MemoryStaysBounded()
    {
        await using var pipe = new TestPipeline(ingestCapacity: 64, partitions: 1, partitionCapacity: 16);
        var p = TestPipeline.Patient(1, SensorType.HeartRate);
        pipe.Live.Register(p, pipe.Clock.NowMs);
        pipe.Load.Microseconds = 2000;          // paket başına 2 ms işlem → en fazla ~500 paket/sn
        await pipe.StartAsync();

        for (var seq = 1; seq <= 2000; seq++)
            pipe.Ingest.Writer.TryWrite(TestPipeline.Vital(p.Sensors[0], 1, seq, 70, pipe.Clock.NowMs));

        var c = pipe.Metrics.Read();
        Assert.True(c.IngestDropped > 1500, $"düşen: {c.IngestDropped}");
        Assert.True(pipe.Ingest.Count <= 64);
        Assert.True(c.BackPressureWaits > 0);
        pipe.Load.Microseconds = 0;
        await pipe.WaitUntilAsync(() => pipe.Ingest.Count == 0 && pipe.Dispatcher.PartitionDepths().Sum() == 0);
        Assert.True(pipe.Metrics.Read().GapPackets > 0);   // düşen paketler alıcıda boşluk olarak görülür
    }

    [Fact]
    public async Task Network_PacketLoss_IsCloseToConfiguredRate()
    {
        await using var pipe = new TestPipeline(ingestCapacity: 100_000);
        var p = TestPipeline.Patient(1, SensorType.HeartRate);
        pipe.Live.Register(p, pipe.Clock.NowMs);
        pipe.Network.SetConditions(new NetworkConditions { PacketLossPercent = 20 });
        await pipe.StartAsync();

        for (var seq = 1; seq <= 20_000; seq++)
            pipe.Network.Send(TestPipeline.Vital(p.Sensors[0], 1, seq, 70, pipe.Clock.NowMs));

        var lost = pipe.Metrics.Read().NetworkLost;
        Assert.InRange(lost / 20_000.0, 0.18, 0.22);
        await pipe.WaitUntilAsync(() => pipe.Metrics.Read().Processed == 20_000 - lost);
        // Alıcı taraf kaybı sıra numarası boşluğu olarak tespit eder (sondaki kayıplar hariç).
        Assert.InRange(pipe.Live.Get(1)!.Sensors[p.Sensors[0].Id].Snapshot().NetMissing, lost - 50, lost);
    }

    [Fact]
    public async Task Network_Latency_DelaysDelivery()
    {
        await using var pipe = new TestPipeline();
        var p = TestPipeline.Patient(1, SensorType.HeartRate);
        pipe.Live.Register(p, pipe.Clock.NowMs);
        pipe.Network.SetConditions(new NetworkConditions { BaseLatencyMs = 300 });
        await pipe.StartAsync();

        var sent = pipe.Clock.NowMs;
        for (var seq = 1; seq <= 10; seq++) pipe.Network.Send(TestPipeline.Vital(p.Sensors[0], 1, seq, 70, sent));
        Assert.Equal(10, pipe.Network.InFlight);
        await pipe.WaitUntilAsync(() => pipe.Metrics.Read().Processed == 10);
        Assert.True(pipe.Clock.NowMs - sent >= 295);
        var trace = pipe.Tap.Latest(10);
        Assert.All(trace, t => Assert.True(t.LatencyMs >= 295, $"gecikme {t.LatencyMs}"));
    }

    [Fact]
    public async Task Network_Jitter_ProducesOutOfOrderDelivery_DetectedBySequenceTracker()
    {
        await using var pipe = new TestPipeline();
        var p = TestPipeline.Patient(1, SensorType.HeartRate);
        pipe.Live.Register(p, pipe.Clock.NowMs);
        pipe.Network.SetConditions(new NetworkConditions { BaseLatencyMs = 20, JitterMs = 200 });
        await pipe.StartAsync();

        for (var seq = 1; seq <= 300; seq++)
        {
            pipe.Network.Send(TestPipeline.Vital(p.Sensors[0], 1, seq, 70, pipe.Clock.NowMs));
            if (seq % 2 == 0) await Task.Delay(5);   // ~130 paket/sn: kayma 64'lük pencerenin içinde kalır
        }
        await pipe.WaitUntilAsync(() => pipe.Metrics.Read().Processed == 300);
        var snap = pipe.Live.Get(1)!.Sensors[p.Sensors[0].Id].Snapshot();
        Assert.True(snap.OutOfOrder > 10, $"sırasız: {snap.OutOfOrder}");
        Assert.Equal(0, snap.NetMissing);   // hepsi sonunda geldi
    }

    [Fact]
    public async Task Network_ManualDisconnect_DropsEverything_UntilReconnected()
    {
        await using var pipe = new TestPipeline();
        var p = TestPipeline.Patient(1, SensorType.HeartRate);
        pipe.Live.Register(p, pipe.Clock.NowMs);
        await pipe.StartAsync();
        var s = p.Sensors[0];
        pipe.Network.RegisterLink(s.Id, s.Key, 1);

        Assert.True(pipe.Network.SetManualDisconnect(s.Id, true));
        for (var seq = 1; seq <= 50; seq++) pipe.Network.Send(TestPipeline.Vital(s, 1, seq, 70, pipe.Clock.NowMs));
        Assert.Equal(50, pipe.Metrics.Read().DisconnectedDrops);

        pipe.Network.ReconnectAll();
        pipe.Network.Send(TestPipeline.Vital(s, 1, 51, 70, pipe.Clock.NowMs));
        await pipe.WaitUntilAsync(() => pipe.Metrics.Read().Processed == 1);
    }

    [Fact]
    public async Task VirtualSensors_ProduceAtConfiguredRates_WithDriftFreeEcgClock()
    {
        await using var pipe = new TestPipeline(ingestCapacity: 100_000);
        var d = TestPipeline.Patient(1);
        pipe.Live.Register(d, pipe.Clock.NowMs);
        await pipe.StartAsync();

        using var cts = new CancellationTokenSource();
        var sim = new PatientSimulation(d, pipe.Network, pipe.Clock, pipe.Metrics, cts.Token);
        sim.Start();
        await Task.Delay(3000);
        await sim.DisposeAsync();

        var live = pipe.Live.Get(1)!;
        await pipe.WaitUntilAsync(() => pipe.Ingest.Count == 0 && pipe.Dispatcher.PartitionDepths().Sum() == 0);
        var vitals = live.Vitals();
        // Faz kayması ≤1 sn olduğundan en az ~2 sn veri: 250 Hz × 2 sn = 500 örnek.
        Assert.InRange(vitals.EcgSamples, 450, 800);
        Assert.NotNull(vitals.HeartRate);
        Assert.NotNull(vitals.SpO2);
        Assert.Equal(0, pipe.Metrics.Read().ProcessingErrors);
    }

    [Fact]
    public async Task PatientSimulation_Dispose_StopsAllSensorLoops()
    {
        await using var pipe = new TestPipeline();
        var d = TestPipeline.Patient(1);
        var sim = new PatientSimulation(d, pipe.Network, pipe.Clock, pipe.Metrics, CancellationToken.None);
        sim.Start();
        var sensors = sim.Sensors.ToList();
        await Task.Delay(1500);
        await sim.DisposeAsync();
        Assert.All(sensors, s => Assert.False(s.Stats().Running));
        var produced = pipe.Metrics.Read().Produced;
        await Task.Delay(300);
        Assert.Equal(produced, pipe.Metrics.Read().Produced);   // döngüler gerçekten durdu
    }
}

[Trait("Category", "Performance")]
public class PerformanceTests
{
    private readonly ITestOutputHelper _out;

    public PerformanceTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public async Task Pipeline_Throughput_Exceeds50kPacketsPerSecond()
    {
        await using var pipe = new TestPipeline(ingestCapacity: 1 << 20, partitions: Environment.ProcessorCount);
        var patients = Enumerable.Range(1, 50).Select(i => TestPipeline.Patient(i, SensorType.HeartRate, SensorType.SpO2)).ToList();
        foreach (var p in patients) pipe.Live.Register(p, pipe.Clock.NowMs);
        await pipe.StartAsync();

        const int perSensor = 4000;   // 50 × 2 × 4000 = 400 bin paket
        var total = patients.Count * 2 * perSensor;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(patients.Select(p => Task.Run(() =>
        {
            foreach (var s in p.Sensors)
                for (var seq = 1; seq <= perSensor; seq++)
                    pipe.Network.Send(TestPipeline.Vital(s, p.Id, seq, 95, pipe.Clock.NowMs));
        })));
        await pipe.WaitUntilAsync(() => pipe.Metrics.Read().Processed == total, 60_000);
        sw.Stop();

        var rate = total / sw.Elapsed.TotalSeconds;
        var lat = pipe.Metrics.Pipeline.Collect();
        _out.WriteLine($"{total:N0} paket {sw.ElapsedMilliseconds} ms → {rate:N0} paket/sn; kuyruk+işleme p95 {lat.P95:F2} ms");
        Assert.True(rate > 50_000, $"verim {rate:N0} paket/sn");
        Assert.Equal(0, pipe.Metrics.Read().IngestDropped);
    }

    [Fact]
    public async Task RealTime_50Patients_250Sensors_NoDrops_LowLatency()
    {
        await using var pipe = new TestPipeline(ingestCapacity: 4096, partitions: 4);
        await pipe.StartAsync();
        using var cts = new CancellationTokenSource();
        var sims = new List<PatientSimulation>();
        for (var i = 1; i <= 50; i++)
        {
            var d = TestPipeline.Patient(i);
            pipe.Live.Register(d, pipe.Clock.NowMs);
            var sim = new PatientSimulation(d, pipe.Network, pipe.Clock, pipe.Metrics, cts.Token);
            sim.Start();
            sims.Add(sim);
        }

        await Task.Delay(2000);                       // ısınma
        pipe.Metrics.EndToEnd.Collect();
        var before = pipe.Metrics.Read();
        await Task.Delay(5000);
        var after = pipe.Metrics.Read();
        var e2e = pipe.Metrics.EndToEnd.Collect();
        await Task.WhenAll(sims.Select(s => s.DisposeAsync().AsTask()));

        var rate = (after.Processed - before.Processed) / 5.0;
        _out.WriteLine($"Gerçek zamanlı: {rate:N0} paket/sn, uçtan uca ort. {e2e.Average:F2} ms, p95 {e2e.P95:F2} ms, p99 {e2e.P99:F2} ms, maks {e2e.Max:F2} ms");
        // 50 × (EKG 25 + nabız 1 + SpO₂ 1 + solunum 0,5 + sıcaklık 0,2) ≈ 1385 paket/sn
        Assert.InRange(rate, 1100, 1700);
        Assert.Equal(0, after.IngestDropped);
        Assert.True(e2e.P95 < 50, $"p95 {e2e.P95:F2} ms");
    }
}
