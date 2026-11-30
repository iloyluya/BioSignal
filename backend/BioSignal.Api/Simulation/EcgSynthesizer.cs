namespace BioSignal.Api.Simulation;

/// <summary>
/// Sentetik EKG üreticisi (eğitim amaçlı, tanısal değeri yoktur).
/// <para>
/// Her kalp atımı P, Q, R, S ve T dalgalarını temsil eden Gauss tepelerinin toplamıdır
/// (McSharry ve ark. 2003'teki dinamik modelin zaman alanındaki basitleştirilmiş hâli).
/// QT aralığı Bazett ilişkisine benzer biçimde √RR ile ölçeklenir; böylece taşikardide
/// T dalgası R'ye yaklaşır, bradikardide uzaklaşır. Kalp hızı değişkenliği (HRV), solunum
/// kaynaklı sinüs aritmisi, taban çizgisi kayması ve ölçüm gürültüsü eklenir.
/// </para>
/// Düzensiz ritim senaryosunda RR aralıkları rastgele dağılır, P dalgası kaybolur ve
/// küçük genlikli fibrilasyon dalgaları eklenir.
/// <para>Tek bir sensör görevi tarafından kullanılır; thread-safe değildir (gerek yoktur).</para>
/// </summary>
public sealed class EcgSynthesizer
{
    private readonly int _fs;
    private readonly Random _rng;
    private readonly double _wanderPhase;
    private long _index;
    private double _prevR = -10, _nextR = 0.32;
    private double _prevScale = 1, _nextScale = 1;
    private double _amplitude;

    public EcgSynthesizer(int sampleRateHz, int seed)
    {
        _fs = sampleRateHz;
        _rng = new Random(seed);
        _wanderPhase = _rng.NextDouble() * Math.PI * 2;
        _amplitude = 0.9 + _rng.NextDouble() * 0.35;
    }

    public int SampleRate => _fs;

    /// <summary>Bir sonraki üretilecek örneğin mutlak indeksi.</summary>
    public long SampleIndex => _index;

    /// <summary>Son üretilen RR aralığı (saniye).</summary>
    public double LastRrSeconds { get; private set; } = 0.8;

    /// <summary>Üretilen R tepesi sayısı (testlerde doğrulama için).</summary>
    public long BeatCount { get; private set; }

    /// <summary><paramref name="dest"/> uzunluğu kadar örnek üretir.</summary>
    public void Generate(Span<float> dest, double heartRate, bool irregular)
    {
        for (var i = 0; i < dest.Length; i++)
        {
            var t = _index / (double)_fs;
            // Bir sonraki R tepesini 60 ms geçince pencereyi kaydır: artık "önceki" atım odur.
            if (t >= _nextR + 0.06)
            {
                _prevR = _nextR;
                _prevScale = _nextScale;
                var rr = NextRr(heartRate, irregular, t);
                LastRrSeconds = rr;
                _nextR += rr;
                _nextScale = Math.Sqrt(Math.Clamp(rr, 0.3, 1.6));
                BeatCount++;
            }

            var v = Beat(t - _prevR, _prevScale, irregular) + Beat(t - _nextR, _nextScale, irregular);
            v *= _amplitude;
            v += 0.045 * Math.Sin(2 * Math.PI * 0.21 * t + _wanderPhase);          // taban kayması (solunum)
            if (irregular) v += 0.035 * Math.Sin(2 * Math.PI * 5.7 * t + 0.9 * Math.Sin(2 * Math.PI * 0.6 * t)); // f-dalgaları
            v += 0.009 * PhysiologyModel.Gaussian(_rng);                             // ölçüm gürültüsü
            dest[i] = (float)v;
            _index++;
        }
    }

    /// <summary>Örnek üretmeden akışı ileri sarar (sensör duraklatılıp yeniden açıldığında).</summary>
    public void Skip(long samples, double heartRate)
    {
        if (samples <= 0) return;
        _index += samples;
        var t = _index / (double)_fs;
        while (_nextR + 0.06 <= t)
        {
            _prevR = _nextR;
            _nextR += Math.Max(0.25, 60.0 / Math.Max(heartRate, 20));
        }
    }

    private double NextRr(double hr, bool irregular, double t)
    {
        var baseRr = 60.0 / Math.Clamp(hr, 20, 240);
        double rr;
        if (irregular)
        {
            rr = baseRr * (0.62 + _rng.NextDouble() * 0.76);
        }
        else
        {
            var rsa = 0.025 * Math.Sin(2 * Math.PI * 0.21 * t);
            rr = baseRr * (1 + rsa + 0.018 * PhysiologyModel.Gaussian(_rng));
        }
        return Math.Clamp(rr, 0.26, 2.5);
    }

    /// <summary>R tepesine göre <paramref name="u"/> saniye uzaktaki tek atımın katkısı.</summary>
    private static double Beat(double u, double s, bool irregular)
    {
        if (u < -0.45 || u > 0.75) return 0;
        var v = 0.0;
        if (!irregular) v += G(u, -0.165 * s, 0.024, 0.13);   // P
        v += G(u, -0.028, 0.0085, -0.11);                       // Q
        v += G(u, 0.0, 0.0105, 1.18);                           // R
        v += G(u, 0.031, 0.0105, -0.27);                        // S
        v += G(u, 0.265 * s, 0.047 * s, 0.31);                  // T
        return v;
    }

    private static double G(double u, double mu, double sigma, double a)
    {
        var z = (u - mu) / sigma;
        return a * Math.Exp(-0.5 * z * z);
    }
}
