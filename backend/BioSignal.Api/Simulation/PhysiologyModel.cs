using BioSignal.Api.Domain;

namespace BioSignal.Api.Simulation;

public readonly record struct VitalTargets(double HeartRate, double SpO2, double Temperature, double Respiration);

public readonly record struct VitalSnapshot(double HeartRate, double SpO2, double Temperature, double Respiration, bool Irregular);

/// <summary>Senaryo → hedef değerler. Değerler eğitim amaçlıdır.</summary>
public static class ScenarioCatalog
{
    public static VitalTargets Targets(PatientScenario s) => s switch
    {
        PatientScenario.Tachycardia => new(138, 96, 37.2, 21),
        PatientScenario.Bradycardia => new(43, 96, 36.5, 12),
        PatientScenario.Hypoxemia => new(106, 85.5, 37.0, 27),
        PatientScenario.Fever => new(110, 95, 39.2, 22),
        PatientScenario.Arrhythmia => new(96, 95, 36.9, 17),
        _ => new(74, 97.5, 36.8, 15),
    };

    public static string Label(PatientScenario s) => s switch
    {
        PatientScenario.Normal => "Normal sinüs ritmi",
        PatientScenario.Tachycardia => "Hızlanmış ritim (taşikardi)",
        PatientScenario.Bradycardia => "Yavaşlamış ritim (bradikardi)",
        PatientScenario.Hypoxemia => "Düşük oksijen senaryosu",
        PatientScenario.Fever => "Ateş senaryosu",
        PatientScenario.Arrhythmia => "Düzensiz ritim",
        _ => s.ToString(),
    };
}

/// <summary>
/// Hastanın yaşamsal değerlerini üreten basit stokastik model.
/// <para>
/// Her değer, senaryo hedefine doğru çekilen bir Ornstein–Uhlenbeck sürecidir:
/// <c>x(t+dt) = μ + (x − μ)·e^(−θ·dt) + σ·√((1 − e^(−2θ·dt)) / 2θ)·N(0,1)</c>.
/// Kesin (exact) ayrıklaştırma kullanıldığı için zaman adımı ne kadar büyük olursa olsun
/// (canlıda 40 ms, geçmiş veri üretiminde 10 sn) kararlıdır.
/// </para>
/// Birden çok sensör görevi aynı modeli okuduğu için durum bir kilitle korunur.
/// </summary>
public sealed class PhysiologyModel
{
    private readonly object _gate = new();
    private readonly Random _rng;
    private readonly VitalTargets _personal;
    private VitalTargets _targets;
    private double _hr, _spo2, _temp, _rr;
    private double _lastMs;

    // Geri çağırma hızları (1/sn) ve gürültü şiddetleri
    private const double ThetaHr = 0.12, SigmaHr = 1.6;
    private const double ThetaSpO2 = 0.08, SigmaSpO2 = 0.35;
    private const double ThetaTemp = 0.025, SigmaTemp = 0.012;
    private const double ThetaRr = 0.10, SigmaRr = 0.55;

    public PhysiologyModel(PatientScenario scenario, int seed, double nowMs)
    {
        _rng = new Random(seed);
        // Hastaya özgü küçük sapmalar — her monitör birebir aynı görünmesin.
        _personal = new VitalTargets(
            HeartRate: (_rng.NextDouble() - 0.5) * 12,
            SpO2: (_rng.NextDouble() - 0.5) * 1.5,
            Temperature: (_rng.NextDouble() - 0.5) * 0.5,
            Respiration: (_rng.NextDouble() - 0.5) * 4);
        Scenario = scenario;
        _targets = Combine(ScenarioCatalog.Targets(scenario));
        (_hr, _spo2, _temp, _rr) = (_targets.HeartRate, _targets.SpO2, _targets.Temperature, _targets.Respiration);
        _lastMs = nowMs;
    }

    public PatientScenario Scenario { get; private set; }

    public void SetScenario(PatientScenario scenario)
    {
        lock (_gate)
        {
            Scenario = scenario;
            _targets = Combine(ScenarioCatalog.Targets(scenario));
        }
    }

    /// <summary>Modeli <paramref name="nowMs"/> anına ilerletir ve anlık değerleri döndürür.</summary>
    public VitalSnapshot Sample(double nowMs)
    {
        lock (_gate)
        {
            var dt = (nowMs - _lastMs) / 1000.0;
            if (dt > 0)
            {
                _lastMs = nowMs;
                dt = Math.Min(dt, 60);
                _hr = Step(_hr, _targets.HeartRate, ThetaHr, Scenario == PatientScenario.Arrhythmia ? SigmaHr * 2.5 : SigmaHr, dt);
                _spo2 = Step(_spo2, _targets.SpO2, ThetaSpO2, SigmaSpO2, dt);
                _temp = Step(_temp, _targets.Temperature, ThetaTemp, SigmaTemp, dt);
                _rr = Step(_rr, _targets.Respiration, ThetaRr, SigmaRr, dt);

                _hr = Math.Clamp(_hr, 25, 220);
                _spo2 = Math.Clamp(_spo2, 60, 100);
                _temp = Math.Clamp(_temp, 33, 42.5);
                _rr = Math.Clamp(_rr, 4, 50);
            }
            return new VitalSnapshot(_hr, _spo2, _temp, _rr, Scenario == PatientScenario.Arrhythmia);
        }
    }

    /// <summary>Ölçüm gürültüsü için standart normal sayı (aynı kilit altında).</summary>
    public double NextGaussian()
    {
        lock (_gate) return Gaussian(_rng);
    }

    private double Step(double x, double mu, double theta, double sigma, double dt)
    {
        var decay = Math.Exp(-theta * dt);
        var sd = sigma * Math.Sqrt((1 - decay * decay) / (2 * theta));
        return mu + (x - mu) * decay + sd * Gaussian(_rng);
    }

    private VitalTargets Combine(VitalTargets t) => new(
        t.HeartRate + _personal.HeartRate,
        Math.Min(99.5, t.SpO2 + _personal.SpO2),
        t.Temperature + _personal.Temperature,
        t.Respiration + _personal.Respiration);

    /// <summary>Box–Muller dönüşümü.</summary>
    internal static double Gaussian(Random rng)
    {
        var u1 = 1.0 - rng.NextDouble();
        var u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}
