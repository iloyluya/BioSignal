namespace BioSignal.Api.Signal;

/// <summary>
/// Akış üzerinde çalışan basit R tepesi dedektörü (Pan–Tompkins'in hafifletilmiş hâli).
/// <list type="bullet">
/// <item>Genlik zarfı yavaşça sönümlenen bir tepe izleyicisiyle takip edilir (uyarlanır eşik).</item>
/// <item>Eşiği aşan yerel maksimumlar, 250 ms refrakter süre dışında ise R tepesi sayılır.</item>
/// <item>Son 6 RR aralığının ortalamasından kalp hızı hesaplanır.</item>
/// </list>
/// Örnek indekslerinde boşluk (kayıp paket) olursa durum sıfırlanır; yanlış RR üretilmez.
/// Tek bir işleme bölümü tarafından çağrılır; çağıran taraf kilit sağlar.
/// </summary>
public sealed class RPeakDetector
{
    private readonly int _fs;
    private readonly double _decay;
    private readonly int _refractory;
    private readonly Queue<double> _rr = new();
    private readonly List<RrInterval> _recent = new();
    private long _expected = -1;
    private long _lastPeak = -1;
    private double _env;
    private float _p1, _p2;
    private int _primed;

    public RPeakDetector(int sampleRateHz)
    {
        _fs = sampleRateHz;
        _decay = Math.Exp(-1.0 / (sampleRateHz * 2.5));
        _refractory = (int)(sampleRateHz * 0.25);
    }

    /// <summary>Hesaplanan kalp hızı (bpm); henüz yeterli atım yoksa null.</summary>
    public double? HeartRate { get; private set; }

    public long PeakCount { get; private set; }

    public void Process(long index, ReadOnlySpan<float> samples)
    {
        for (var i = 0; i < samples.Length; i++) Process(index + i, samples[i]);
    }

    public void Process(long index, float v)
    {
        if (_expected >= 0 && index != _expected)
        {
            if (index < _expected) return;      // geride kalan örnek — yok say
            if (index - _expected > _fs / 4) Reset();
        }
        _expected = index + 1;

        _env = Math.Max(_env * _decay, v);
        var threshold = Math.Max(0.3, _env * 0.55);

        // 1 örnek gecikmeli yerel maksimum: p2 < p1 >= v
        if (_primed >= 2 && _p1 > threshold && _p1 > _p2 && _p1 >= v)
        {
            var peakIndex = index - 1;
            if (_lastPeak < 0 || peakIndex - _lastPeak >= _refractory)
            {
                if (_lastPeak >= 0)
                {
                    var rrMs = (peakIndex - _lastPeak) * 1000.0 / _fs;
                    if (rrMs is > 250 and < 2600)
                    {
                        _rr.Enqueue(rrMs);
                        if (_rr.Count > 6) _rr.Dequeue();
                        HeartRate = 60000.0 / _rr.Average();
                        _recent.Add(new RrInterval(peakIndex, rrMs));
                        if (_recent.Count > 120) _recent.RemoveRange(0, _recent.Count - 120);
                    }
                }
                _lastPeak = peakIndex;
                PeakCount++;
            }
        }

        _p2 = _p1;
        _p1 = v;
        if (_primed < 2) _primed++;
    }

    /// <summary>Son RR aralıkları (taşikogram için).</summary>
    public RrInterval[] RecentIntervals() => _recent.ToArray();

    public void Reset()
    {
        _lastPeak = -1;
        _primed = 0;
        _rr.Clear();
        HeartRate = null;
    }
}

public readonly record struct RrInterval(long SampleIndex, double Milliseconds);
