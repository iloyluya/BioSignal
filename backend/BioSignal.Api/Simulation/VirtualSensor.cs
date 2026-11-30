using System.Buffers;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;

namespace BioSignal.Api.Simulation;

public readonly record struct SensorRuntimeStats(
    int SensorId,
    string SensorKey,
    int PatientId,
    SensorType Type,
    int IntervalMs,
    bool Enabled,
    long Sequence,
    long PacketsProduced,
    double LastProducedAtMs,
    double StartedAtMs,
    bool Running);

/// <summary>
/// Sanal sensör tabanı. Her sensör kendi asenkron üretim döngüsüne sahiptir
/// (<see cref="RunAsync"/>): <see cref="PeriodicTimer"/> ile periyodik uyanır, paket üretir ve
/// taşıma katmanına (ağ simülatörü) bırakır.
/// <para>
/// Döngü bir iş parçacığını bloklamaz: <c>await timer.WaitForNextTickAsync</c> sırasında
/// iş parçacığı havuza döner. 50 hasta × 5 sensör = 250 eşzamanlı döngü, birkaç havuz
/// iş parçacığıyla çalışır. Her döngü kendi <see cref="CancellationToken"/>'ı ile ayrı ayrı durdurulabilir.
/// </para>
/// </summary>
public abstract class VirtualSensor
{
    private long _sequence;
    private long _produced;
    private long _lastProducedTicks;
    private volatile bool _enabled;
    private volatile bool _running;

    protected VirtualSensor(SensorDescriptor descriptor, int patientId, PhysiologyModel physiology)
    {
        SensorId = descriptor.Id;
        SensorKey = descriptor.Key;
        Type = descriptor.Type;
        IntervalMs = Math.Max(10, descriptor.IntervalMs);
        PatientId = patientId;
        Physiology = physiology;
        _enabled = descriptor.Enabled;
    }

    public int SensorId { get; }
    public string SensorKey { get; }
    public SensorType Type { get; }
    public int IntervalMs { get; }
    public int PatientId { get; }
    protected PhysiologyModel Physiology { get; }
    public double StartedAtMs { get; private set; }

    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public SensorRuntimeStats Stats() => new(
        SensorId, SensorKey, PatientId, Type, IntervalMs, _enabled,
        Interlocked.Read(ref _sequence), Interlocked.Read(ref _produced),
        Interlocked.Read(ref _lastProducedTicks) / 1000.0, StartedAtMs, _running);

    public async Task RunAsync(IPacketTransport transport, IClock clock, PipelineMetrics metrics, CancellationToken ct)
    {
        _running = true;
        try
        {
            // Rastgele faz kayması: tüm sensörler aynı milisaniyede uyanıp ani yük (thundering herd) oluşturmasın.
            await Task.Delay(Random.Shared.Next(0, Math.Min(IntervalMs, 1000)), ct).ConfigureAwait(false);
            StartedAtMs = clock.NowMs;
            OnStart(StartedAtMs);

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(IntervalMs));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var now = clock.NowMs;
                if (!_enabled)
                {
                    OnPaused(now);
                    continue;
                }

                var packet = Produce(now, Interlocked.Read(ref _sequence) + 1);
                if (packet is null) continue;

                Interlocked.Increment(ref _sequence);
                Interlocked.Increment(ref _produced);
                Interlocked.Exchange(ref _lastProducedTicks, (long)(now * 1000));
                metrics.Produced();
                transport.Send(packet);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // normal kapanış
        }
        finally
        {
            _running = false;
        }
    }

    protected virtual void OnStart(double nowMs) { }

    protected virtual void OnPaused(double nowMs) { }

    /// <summary>Paket üretir; üretilecek veri yoksa null.</summary>
    protected abstract SensorPacket? Produce(double nowMs, long sequence);
}

/// <summary>
/// Sanal EKG sensörü — 250 Hz örnekleme.
/// <para>
/// Windows'ta zamanlayıcı çözünürlüğü ~15,6 ms olduğundan 40 ms'lik periyot gerçekte 46,9 ms
/// sürebilir. Sabit "paket başına 10 örnek" üretilseydi akış 250 Hz yerine ~213 Hz'e düşerdi.
/// Bunun yerine her uyanışta <em>geçen gerçek süreye göre borçlu olunan</em> örnek sayısı
/// hesaplanır (kaymasız örnek saati). Böylece uzun vadede örnekleme hızı tam 250 Hz kalır.
/// </para>
/// </summary>
public sealed class EcgSensor : VirtualSensor
{
    private readonly EcgSynthesizer _synth;
    private double _clockOriginMs;
    private long _generatedAtOrigin;

    public EcgSensor(SensorDescriptor d, int patientId, PhysiologyModel physiology, int seed)
        : base(d, patientId, physiology)
    {
        _synth = new EcgSynthesizer(SensorCatalog.EcgSampleRateHz, seed);
    }

    protected override void OnStart(double nowMs)
    {
        _clockOriginMs = nowMs;
        _generatedAtOrigin = _synth.SampleIndex;
    }

    protected override void OnPaused(double nowMs)
    {
        // Duraklatılmışken örnek saatini ileri taşı; açıldığında birikmiş örnek patlaması olmasın.
        var due = DueSamples(nowMs);
        if (due > 0) _synth.Skip(due, Physiology.Sample(nowMs).HeartRate);
    }

    private long DueSamples(double nowMs) =>
        (long)((nowMs - _clockOriginMs) * SensorCatalog.EcgSampleRateHz / 1000.0) - (_synth.SampleIndex - _generatedAtOrigin);

    protected override SensorPacket? Produce(double nowMs, long sequence)
    {
        var due = DueSamples(nowMs);
        if (due <= 0) return null;
        var vitals = Physiology.Sample(nowMs);
        if (due > SensorCatalog.EcgSampleRateHz)
        {
            // 1 saniyeden fazla geride kaldık (ör. GC duraklaması) — kalanı atla, gerçek zamanı koru.
            _synth.Skip(due - SensorCatalog.EcgSampleRateHz / 10, vitals.HeartRate);
            due = SensorCatalog.EcgSampleRateHz / 10;
        }

        var count = (int)due;
        var buffer = ArrayPool<float>.Shared.Rent(count);
        var first = _synth.SampleIndex;
        _synth.Generate(buffer.AsSpan(0, count), vitals.HeartRate, vitals.Irregular);

        var packet = new SensorPacket
        {
            SensorId = SensorId,
            SensorKey = SensorKey,
            PatientId = PatientId,
            Type = SensorType.Ecg,
            Sequence = sequence,
            ProducedAtMs = nowMs,
            FirstSampleIndex = first,
        };
        packet.AttachSamples(buffer, count);
        return packet;
    }
}

/// <summary>Tekil değer üreten sensör (nabız, SpO₂, sıcaklık, solunum) — ölçüm gürültüsü ve çözünürlükle.</summary>
public sealed class VitalSignSensor : VirtualSensor
{
    public VitalSignSensor(SensorDescriptor d, int patientId, PhysiologyModel physiology)
        : base(d, patientId, physiology) { }

    protected override SensorPacket? Produce(double nowMs, long sequence)
    {
        var v = Physiology.Sample(nowMs);
        var noise = Physiology.NextGaussian();
        float value = Type switch
        {
            SensorType.HeartRate => MathF.Round((float)(v.HeartRate + noise * 1.1)),
            SensorType.SpO2 => MathF.Round((float)Math.Clamp(v.SpO2 + noise * 0.45, 50, 100)),
            SensorType.Temperature => MathF.Round((float)(v.Temperature + noise * 0.03), 1),
            SensorType.Respiration => MathF.Round((float)Math.Max(2, v.Respiration + noise * 0.7)),
            _ => 0,
        };

        return new SensorPacket
        {
            SensorId = SensorId,
            SensorKey = SensorKey,
            PatientId = PatientId,
            Type = Type,
            Sequence = sequence,
            ProducedAtMs = nowMs,
            Value = value,
        };
    }
}
