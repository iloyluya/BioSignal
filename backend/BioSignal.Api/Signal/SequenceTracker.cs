using BioSignal.Api.Domain;

namespace BioSignal.Api.Signal;

/// <summary>
/// Sıra numarası denetimi — IPsec/DTLS'teki "anti-replay" kayan pencere tekniği.
/// <para>
/// En yüksek görülen numara ve onun gerisindeki 64 numaranın alınıp alınmadığını tutan
/// 64 bitlik bir bit maskesi saklanır. Bu sayede O(1) bellek ve zamanla şunlar ayırt edilir:
/// sıralı paket, boşluk (kayıp), geç gelen (sırasız) paket, kopya ve pencere dışı çok eski paket.
/// </para>
/// Thread-safe değildir; çağıran taraf sensör başına kilit tutar.
/// </summary>
public sealed class SequenceTracker
{
    public const int WindowSize = 64;

    private long _highest = -1;
    private long _first;
    private ulong _window;

    public long Highest => _highest;

    /// <summary>Boşluk olarak sayılan (eksik) paket sayısı.</summary>
    public long MissingDetected { get; private set; }

    /// <summary>Boşluk sanılan ama sonradan gelen paket sayısı.</summary>
    public long Recovered { get; private set; }

    public long OutOfOrder { get; private set; }
    public long Duplicates { get; private set; }
    public long TooOld { get; private set; }

    /// <summary>Şu an hâlâ eksik sayılan paket (tahmini net kayıp).</summary>
    public long NetMissing => MissingDetected - Recovered;

    public SequenceResult Observe(long seq, out long gap)
    {
        gap = 0;
        if (_highest < 0)
        {
            _highest = seq;
            _first = seq;
            _window = 1;
            return SequenceResult.InOrder;
        }

        if (seq > _highest)
        {
            var shift = seq - _highest;
            _window = shift >= WindowSize ? 0 : _window << (int)shift;
            _window |= 1;
            _highest = seq;
            gap = shift - 1;
            if (gap == 0) return SequenceResult.InOrder;
            MissingDetected += gap;
            return SequenceResult.Gap;
        }

        var offset = _highest - seq;
        if (offset >= WindowSize)
        {
            TooOld++;
            return SequenceResult.TooOld;
        }

        var bit = 1UL << (int)offset;
        if ((_window & bit) != 0)
        {
            Duplicates++;
            return SequenceResult.Duplicate;
        }

        _window |= bit;
        OutOfOrder++;
        // İlk görülen numaradan küçük numaralar hiç "eksik" sayılmamıştı; kurtarılan sayılmaz.
        // Boşluklar yalnızca ilk görülen numaranın üstünde sayılır.
        if (seq > _first) Recovered++;
        return SequenceResult.Late;
    }
}
