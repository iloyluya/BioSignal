using System.Collections.Concurrent;
using BioSignal.Api.Domain;
using BioSignal.Api.Signal;

namespace BioSignal.Api.State;

public readonly record struct VitalValue(float Value, double AtMs);

public sealed record EcgChunk(long FirstIndex, float[] Samples);

/// <summary>
/// Sensör başına canlı durum: son sıra numarası, son alınma zamanı, gecikme istatistiği ve
/// sıra denetimi sayaçları. İşleme bölümü (yazar) ile bekçi/yayın servisleri (okuyucular)
/// arasında paylaşıldığı için küçük bir kilitle korunur.
/// </summary>
public sealed class SensorLiveState
{
    private readonly object _gate = new();
    private readonly SequenceTracker _tracker = new();
    private long _received;
    private double _lastReceivedMs, _lastProducedMs, _lastLatencyMs, _ewmaLatencyMs;
    private bool _hasLatency;

    public SensorLiveState(int sensorId, string key, SensorType type, int intervalMs, bool enabled, double registeredAtMs)
    {
        SensorId = sensorId;
        SensorKey = key;
        Type = type;
        IntervalMs = intervalMs;
        Enabled = enabled;
        RegisteredAtMs = registeredAtMs;
    }

    public int SensorId { get; }
    public string SensorKey { get; }
    public SensorType Type { get; }
    public int IntervalMs { get; }
    public double RegisteredAtMs { get; private set; }
    public volatile bool Enabled;

    public void ReEnable(double nowMs)
    {
        lock (_gate) RegisteredAtMs = nowMs;   // bekçi, açıldıktan hemen sonra kopma saymasın
        Enabled = true;
    }

    public SequenceResult Observe(long sequence, double producedAtMs, double nowMs, double latencyMs, out long gap)
    {
        lock (_gate)
        {
            var r = _tracker.Observe(sequence, out gap);
            _received++;
            if (r is SequenceResult.InOrder or SequenceResult.Gap)
            {
                _lastProducedMs = producedAtMs;
            }
            _lastReceivedMs = nowMs;
            _lastLatencyMs = latencyMs;
            // Üstel hareketli ortalama (α = 0.2) — ani sıçramalara karşı yumuşatılmış gecikme.
            _ewmaLatencyMs = _hasLatency ? _ewmaLatencyMs * 0.8 + latencyMs * 0.2 : latencyMs;
            _hasLatency = true;
            return r;
        }
    }

    public SensorLiveSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new SensorLiveSnapshot(SensorId, SensorKey, Type, IntervalMs, Enabled, _received,
                _tracker.Highest, _lastReceivedMs, _lastProducedMs, _lastLatencyMs, _ewmaLatencyMs,
                _tracker.MissingDetected, _tracker.NetMissing, _tracker.OutOfOrder, _tracker.Duplicates, _tracker.TooOld,
                RegisteredAtMs);
        }
    }
}

public readonly record struct SensorLiveSnapshot(
    int SensorId,
    string SensorKey,
    SensorType Type,
    int IntervalMs,
    bool Enabled,
    long Received,
    long HighestSequence,
    double LastReceivedMs,
    double LastProducedMs,
    double LastLatencyMs,
    double EwmaLatencyMs,
    long MissingDetected,
    long NetMissing,
    long OutOfOrder,
    long Duplicates,
    long TooOld,
    double RegisteredAtMs);

/// <summary>
/// Bir hastanın canlı (bellek içi) durumu: son yaşamsal değerler, yayınlanmayı bekleyen EKG
/// parçaları ve R tepesi dedektörü.
/// <para>
/// Yazma işlemleri aynı hastanın tüm paketlerini işleyen tek bir işleme bölümünden gelir
/// (bölümleme hastaya göredir). Okuma ise yayın, bekçi ve API iş parçacıklarından yapılır.
/// Bu yüzden durum kısa tutulan tek bir kilitle korunur.
/// </para>
/// EKG yayın tamponunda "tampon değişimi" (buffer swap) kullanılır: yayıncı dolu listeyi boş bir
/// listeyle değiştirir ve kilidi hemen bırakır; serileştirme kilit dışında yapılır.
/// </summary>
public sealed class PatientLiveState
{
    private readonly object _gate = new();
    private readonly RPeakDetector _detector = new(SensorCatalog.EcgSampleRateHz);
    private List<EcgChunk> _pendingEcg = new();
    private VitalValue? _hr, _spo2, _temp, _rr;
    private double? _ecgHr;
    private long _ecgSamples;

    public PatientLiveState(PatientDescriptor d)
    {
        Descriptor = d;
    }

    public PatientDescriptor Descriptor { get; private set; }
    public int PatientId => Descriptor.Id;

    public ConcurrentDictionary<int, SensorLiveState> Sensors { get; } = new();

    public void UpdateDescriptor(PatientDescriptor d) => Descriptor = d;

    public void SetVital(SensorType type, float value, double atMs)
    {
        var v = new VitalValue(value, atMs);
        lock (_gate)
        {
            switch (type)
            {
                case SensorType.HeartRate: _hr = v; break;
                case SensorType.SpO2: _spo2 = v; break;
                case SensorType.Temperature: _temp = v; break;
                case SensorType.Respiration: _rr = v; break;
            }
        }
    }

    /// <summary>EKG örneklerini yayın tamponuna ekler; sıralı ise R tepesi dedektörüne de verir.</summary>
    public void AppendEcg(long firstIndex, ReadOnlySpan<float> samples, bool inOrder)
    {
        var copy = samples.ToArray();   // paket tamponu havuza dönecek; yayın için kalıcı kopya
        lock (_gate)
        {
            _pendingEcg.Add(new EcgChunk(firstIndex, copy));
            _ecgSamples += copy.Length;
            // Yayıncı uzun süre boşaltmazsa (istemci yok vb.) bellek sınırsız büyümesin: ~4 sn tut.
            if (_pendingEcg.Count > 120) _pendingEcg.RemoveRange(0, _pendingEcg.Count - 120);
            if (inOrder)
            {
                _detector.Process(firstIndex, copy);
                _ecgHr = _detector.HeartRate;
            }
        }
    }

    /// <summary>Bekleyen EKG parçalarını alır (çift tampon değişimi).</summary>
    public List<EcgChunk>? DrainEcg()
    {
        lock (_gate)
        {
            if (_pendingEcg.Count == 0) return null;
            // Dolu liste çağırana devredilir; yazarlar hemen yeni (boş) listeye devam eder.
            var full = _pendingEcg;
            _pendingEcg = new List<EcgChunk>(Math.Max(4, full.Count));
            return full;
        }
    }

    public RrInterval[] RecentRr()
    {
        lock (_gate) return _detector.RecentIntervals();
    }

    public PatientVitals Vitals()
    {
        lock (_gate) return new PatientVitals(_hr, _spo2, _temp, _rr, _ecgHr, _ecgSamples);
    }
}

public readonly record struct PatientVitals(
    VitalValue? HeartRate,
    VitalValue? SpO2,
    VitalValue? Temperature,
    VitalValue? Respiration,
    double? EcgHeartRate,
    long EcgSamples);

/// <summary>Tüm hastaların canlı durumu — thread-safe sözlük.</summary>
public sealed class LiveStateStore
{
    private readonly ConcurrentDictionary<int, PatientLiveState> _patients = new();

    public PatientLiveState Register(PatientDescriptor d, double nowMs)
    {
        var state = _patients.AddOrUpdate(d.Id, _ => new PatientLiveState(d), (_, existing) =>
        {
            existing.UpdateDescriptor(d);
            return existing;
        });
        foreach (var s in d.Sensors) RegisterSensor(d.Id, s, nowMs);
        return state;
    }

    public SensorLiveState? RegisterSensor(int patientId, SensorDescriptor s, double nowMs)
    {
        if (!_patients.TryGetValue(patientId, out var p)) return null;
        return p.Sensors.GetOrAdd(s.Id, _ => new SensorLiveState(s.Id, s.Key, s.Type, s.IntervalMs, s.Enabled, nowMs));
    }

    public void RemoveSensor(int patientId, int sensorId)
    {
        if (_patients.TryGetValue(patientId, out var p)) p.Sensors.TryRemove(sensorId, out _);
    }

    public bool Remove(int patientId) => _patients.TryRemove(patientId, out _);

    public PatientLiveState? Get(int patientId) => _patients.TryGetValue(patientId, out var p) ? p : null;

    public ICollection<PatientLiveState> Patients => _patients.Values;

    public int Count => _patients.Count;
}
