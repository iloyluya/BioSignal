using System.Globalization;
using System.Text;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using Microsoft.Data.Sqlite;

namespace BioSignal.Api.Persistence;

public sealed record HistoryPoint(long T, double Avg, double Min, double Max, int N);

public sealed record HistorySeries(SensorType Type, string Label, string Unit, IReadOnlyList<HistoryPoint> Points);

public sealed record HistoryResult(int PatientId, long FromMs, long ToMs, long BucketMs, long RawRows, IReadOnlyList<HistorySeries> Series);

public sealed record HistoryBounds(long? FirstMs, long? LastMs, long Rows);

/// <summary>
/// Geçmiş ölçüm sorguları. Grafikler için veri sunucu tarafında zaman kovalarına (bucket)
/// indirgenir: 24 saatlik 1 Hz veri (~86 bin nokta) tarayıcıya gönderilmez; SQLite içinde
/// <c>GROUP BY ProducedAtMs / kova</c> ile ortalama/min/max hesaplanır.
/// </summary>
public sealed class HistoryRepository
{
    private readonly DatabaseLocation _db;

    public HistoryRepository(DatabaseLocation db) => _db = db;

    public static readonly SensorType[] VitalTypes =
        { SensorType.HeartRate, SensorType.SpO2, SensorType.Temperature, SensorType.Respiration };

    public async Task<HistoryResult> QueryAsync(int patientId, long fromMs, long toMs, IReadOnlyList<SensorType> types,
        int maxPoints, CancellationToken ct)
    {
        maxPoints = Math.Clamp(maxPoints, 20, 2000);
        var span = Math.Max(1, toMs - fromMs);
        var bucket = Math.Max(1000, (long)Math.Ceiling(span / (double)maxPoints));

        await using var conn = new SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT Type, ProducedAtMs / $bucket AS B, AVG(Value), MIN(Value), MAX(Value), COUNT(*)
            FROM VitalReadings
            WHERE PatientId = $p AND ProducedAtMs >= $from AND ProducedAtMs <= $to AND Type IN ({TypeList(types)})
            GROUP BY Type, B
            ORDER BY Type, B
            """;
        cmd.Parameters.AddWithValue("$bucket", bucket);
        cmd.Parameters.AddWithValue("$p", patientId);
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$to", toMs);

        var map = types.Distinct().ToDictionary(t => t, _ => new List<HistoryPoint>());
        long raw = 0;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var type = (SensorType)r.GetInt32(0);
                var n = r.GetInt32(5);
                raw += n;
                if (map.TryGetValue(type, out var list))
                    list.Add(new HistoryPoint(r.GetInt64(1) * bucket, Math.Round(r.GetDouble(2), 2), r.GetDouble(3), r.GetDouble(4), n));
            }
        }

        var series = map.Select(kv => new HistorySeries(kv.Key, SensorCatalog.Label(kv.Key), SensorCatalog.Unit(kv.Key), kv.Value)).ToList();
        return new HistoryResult(patientId, fromMs, toMs, bucket, raw, series);
    }

    public async Task<HistoryBounds> BoundsAsync(int patientId, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MIN(ProducedAtMs), MAX(ProducedAtMs), COUNT(*) FROM VitalReadings WHERE PatientId = $p";
        cmd.Parameters.AddWithValue("$p", patientId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new HistoryBounds(r.IsDBNull(0) ? null : r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetInt64(2));
    }

    /// <summary>
    /// Ham ölçümleri CSV olarak doğrudan yanıt akışına yazar.
    /// Satırlar veritabanından tek tek okunup akışa yazılır, tümü belleğe alınmaz.
    /// Böylece 1 milyon satır bile sabit bellekle dışa aktarılır. İstemci bağlantıyı keserse
    /// <paramref name="ct"/> iptal edilir ve sorgu durur.
    /// </summary>
    public async Task<long> ExportCsvAsync(Stream output, int patientId, long fromMs, long toMs,
        IReadOnlyList<SensorType> types, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT r.ProducedAtMs, r.ReceivedAtMs, r.ProcessedAtMs, r.Type, r.Value, r.Sequence, r.IsSeed,
                   COALESCE(s.SensorKey, ''), p.Code, p.Name
            FROM VitalReadings r
            LEFT JOIN Sensors s ON s.Id = r.SensorId
            LEFT JOIN Patients p ON p.Id = r.PatientId
            WHERE r.PatientId = $p AND r.ProducedAtMs >= $from AND r.ProducedAtMs <= $to AND r.Type IN ({TypeList(types)})
            ORDER BY r.ProducedAtMs, r.Type
            """;
        cmd.Parameters.AddWithValue("$p", patientId);
        cmd.Parameters.AddWithValue("$from", fromMs);
        cmd.Parameters.AddWithValue("$to", toMs);

        // UTF-8 BOM: Excel'in Türkçe karakterleri doğru açması için.
        await using var writer = new StreamWriter(output, new UTF8Encoding(true), bufferSize: 64 * 1024, leaveOpen: true);
        await writer.WriteLineAsync("# BioSignal — SİMÜLE EDİLMİŞ eğitim verisi; tıbbi kullanım için değildir.");
        await writer.WriteLineAsync("patient_code,patient_name,sensor_key,type,value,unit,sequence,produced_at_utc,received_at_utc,processed_at_utc,latency_ms,source");

        long rows = 0;
        var ci = CultureInfo.InvariantCulture;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var produced = r.GetInt64(0);
            var received = r.GetInt64(1);
            var type = (SensorType)r.GetInt32(3);
            var line = string.Join(',',
                Csv(r.IsDBNull(8) ? "" : r.GetString(8)),
                Csv(r.IsDBNull(9) ? "" : r.GetString(9)),
                Csv(r.GetString(7)),
                type.ToString(),
                r.GetDouble(4).ToString("0.##", ci),
                Csv(SensorCatalog.Unit(type)),
                r.GetInt64(5).ToString(ci),
                TimeFormat.Iso(produced),
                TimeFormat.Iso(received),
                TimeFormat.Iso(r.GetInt64(2)),
                (received - produced).ToString(ci),
                r.GetBoolean(6) ? "seed" : "live");
            await writer.WriteLineAsync(line.AsMemory(), ct);
            if (++rows % 5000 == 0) await writer.FlushAsync(ct);
        }
        await writer.FlushAsync(ct);
        return rows;
    }

    /// <summary>CSV alanı: virgül, tırnak veya satır sonu içeriyorsa tırnakla; formül enjeksiyonunu (=,+,-,@) etkisizleştir.</summary>
    internal static string Csv(string value)
    {
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    /// <summary>Tür listesi enum değerlerinden üretilir (kullanıcı metni SQL'e girmez).</summary>
    private static string TypeList(IReadOnlyList<SensorType> types) =>
        types.Count == 0 ? "-1" : string.Join(',', types.Distinct().Select(t => ((int)t).ToString(CultureInfo.InvariantCulture)));
}
