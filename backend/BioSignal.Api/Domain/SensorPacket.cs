using System.Buffers;

namespace BioSignal.Api.Domain;

/// <summary>
/// Sanal sensörden çıkan tek bir veri paketi. Üretim (ProducedAt) ve alınma (ReceivedAt)
/// zamanını, sıra numarasını ve sensör kimliğini taşır.
/// <para>
/// EKG paketlerinin örnek dizisi <see cref="ArrayPool{T}"/>'dan kiralanır. Paketin son sahibi
/// (işleyici, ağ simülatöründe paketi kaybeden taraf ya da dolu kanaldan paket düşüren geri çağırım)
/// <see cref="Release"/> ile diziyi havuza iade eder. Saniyede binlerce paket üretilirken
/// bu yöntem GC baskısını düşürür.
/// </para>
/// </summary>
public sealed class SensorPacket
{
    private int _released;

    public required int SensorId { get; init; }
    public required string SensorKey { get; init; }
    public required int PatientId { get; init; }
    public required SensorType Type { get; init; }
    public required long Sequence { get; init; }
    public required double ProducedAtMs { get; init; }

    /// <summary>Ağ simülatörü paketi alım kanalına teslim ettiğinde doldurulur.</summary>
    public double ReceivedAtMs { get; set; }

    /// <summary>Tekil ölçüm değeri (nabız, SpO₂, sıcaklık, solunum).</summary>
    public float Value { get; init; }

    /// <summary>EKG için: kiralanmış örnek tamponu (ilk <see cref="SampleCount"/> eleman geçerli).</summary>
    public float[]? Samples { get; private set; }

    public int SampleCount { get; private set; }

    /// <summary>EKG için: bu paketteki ilk örneğin akış içindeki mutlak indeksi.</summary>
    public long FirstSampleIndex { get; init; }

    public ReadOnlySpan<float> SampleSpan => Samples is null ? ReadOnlySpan<float>.Empty : Samples.AsSpan(0, SampleCount);

    public void AttachSamples(float[] rented, int count)
    {
        Samples = rented;
        SampleCount = count;
    }

    /// <summary>Kiralanan tamponu havuza iade eder. Birden çok kez çağrılması güvenlidir.</summary>
    public void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        var s = Samples;
        Samples = null;
        if (s is not null) ArrayPool<float>.Shared.Return(s);
    }
}
