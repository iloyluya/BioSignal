using BioSignal.Api.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Persistence;

/// <summary>
/// Saklama süresi (retention) servisi: 10 dakikada bir eski ölçümleri siler.
/// 50 hasta × 4 ölçüm × 1 Hz ≈ saatte 720 bin satır; temizlik yapılmazsa veritabanı sınırsız büyür.
/// Silme, yazıcıyı uzun süre kilitlememek için 20 bin satırlık parçalar hâlinde yapılır.
/// </summary>
public sealed class RetentionService : BackgroundService
{
    private readonly DatabaseLocation _db;
    private readonly SimulationOptions _options;
    private readonly ILogger<RetentionService> _logger;

    public RetentionService(DatabaseLocation db, IOptions<SimulationOptions> options, ILogger<RetentionService> logger)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
            do
            {
                try { await PurgeAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Saklama temizliği başarısız");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }
    }

    public async Task<long> PurgeAsync(CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow.AddHours(-_options.RetentionHours).ToUnixTimeMilliseconds();
        long total = 0;
        await using var conn = new SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync(ct);
        while (true)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM VitalReadings WHERE Id IN (SELECT Id FROM VitalReadings WHERE ProducedAtMs < $c LIMIT 20000)";
            cmd.Parameters.AddWithValue("$c", cutoff);
            var n = await cmd.ExecuteNonQueryAsync(ct);
            total += n;
            if (n < 20000) break;
            await Task.Delay(50, ct);
        }

        await using (var alerts = conn.CreateCommand())
        {
            alerts.CommandText = "DELETE FROM Alerts WHERE RaisedAtMs < $c AND ResolvedAtMs IS NOT NULL";
            alerts.Parameters.AddWithValue("$c", DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeMilliseconds());
            await alerts.ExecuteNonQueryAsync(ct);
        }

        if (total > 0) _logger.LogInformation("Saklama temizliği: {Count} eski ölçüm silindi", total);
        return total;
    }
}
