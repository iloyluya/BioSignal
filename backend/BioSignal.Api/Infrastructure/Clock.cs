using System.Diagnostics;
using System.Globalization;

namespace BioSignal.Api.Infrastructure;

/// <summary>Zaman kaynağı soyutlaması — testlerde elle ilerletilebilen saat kullanılabilsin diye.</summary>
public interface IClock
{
    /// <summary>Unix epoch'tan bu yana geçen milisaniye (kesirli, yüksek çözünürlüklü).</summary>
    double NowMs { get; }
}

/// <summary>
/// Yüksek çözünürlüklü, monoton ilerleyen duvar saati.
/// <para>
/// <c>DateTime.UtcNow</c> sistem saatine bağlıdır ve NTP düzeltmelerinde geri/ileri atlayabilir.
/// Gecikme ölçümünde bu kabul edilemez; bu yüzden başlangıçta bir kez okunan UTC değerine
/// <see cref="Stopwatch"/> (QueryPerformanceCounter) ile ölçülen geçen süre eklenir.
/// Sonuç: mikrosaniye çözünürlüklü ve asla geri gitmeyen bir zaman damgası.
/// </para>
/// </summary>
public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();

    private static readonly long StartTimestamp = Stopwatch.GetTimestamp();
    private static readonly double StartUnixMs = (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;

    public double NowMs => StartUnixMs + Stopwatch.GetElapsedTime(StartTimestamp).TotalMilliseconds;
}

/// <summary>Birim testleri için elle ilerletilen saat (thread-safe).</summary>
public sealed class ManualClock : IClock
{
    private long _microseconds;

    public ManualClock(double startMs = 1_700_000_000_000) => _microseconds = (long)(startMs * 1000);

    public double NowMs => Interlocked.Read(ref _microseconds) / 1000.0;

    public void Advance(double ms) => Interlocked.Add(ref _microseconds, (long)(ms * 1000));
}

public static class TimeFormat
{
    public static DateTime FromUnixMs(double ms) => DateTime.UnixEpoch.AddMilliseconds(ms);

    public static string Iso(double ms) =>
        FromUnixMs(ms).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
