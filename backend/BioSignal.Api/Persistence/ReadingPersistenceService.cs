using System.Threading.Channels;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using BioSignal.Api.Pipeline;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Persistence;

/// <summary>Veritabanı dosyasının konumu ve bağlantı dizesi.</summary>
public sealed class DatabaseLocation
{
    public DatabaseLocation(IOptions<SimulationOptions> options, IHostEnvironment env)
    {
        var dir = options.Value.DataDirectory;
        Directory = Path.IsPathRooted(dir) ? dir : Path.Combine(env.ContentRootPath, dir);
        FilePath = Path.Combine(Directory, "biosignal.db");
        // Default Timeout: SQLITE_BUSY durumunda (eşzamanlı yazar) 30 sn'ye kadar yeniden dener.
        ConnectionString = $"Data Source={FilePath};Default Timeout=30;Pooling=True";
    }

    public string Directory { get; }
    public string FilePath { get; }
    public string ConnectionString { get; }
}

/// <summary>
/// İşleme hattından gelen ölçümleri toplu hâlde veritabanına yazan tüketici servis.
/// <para>
/// İşleme bölümleri veritabanını asla beklemez: satırlar sınırlı bir kanala atılır
/// (<see cref="BoundedChannelFullMode.DropOldest"/>). Disk yavaşlarsa canlı izleme etkilenmez,
/// yalnızca en eski bekleyen kayıtlar düşer ve bu durum sayılır.
/// Servis, kısa bir biriktirme penceresi bekleyip birikenleri tek işlemde yazar.
/// Kapanışta kuyrukta kalanlar boşaltılır (graceful shutdown).
/// </para>
/// </summary>
public sealed class ReadingPersistenceService : BackgroundService, IReadingSink
{
    private readonly Channel<ReadingRow> _channel;
    private readonly DatabaseLocation _db;
    private readonly PipelineMetrics _metrics;
    private readonly SimulationOptions _options;
    private readonly ILogger<ReadingPersistenceService> _logger;

    public ReadingPersistenceService(DatabaseLocation db, PipelineMetrics metrics, IOptions<SimulationOptions> options,
        ILogger<ReadingPersistenceService> logger)
    {
        _db = db;
        _metrics = metrics;
        _options = options.Value;
        _logger = logger;
        _channel = Channel.CreateBounded<ReadingRow>(
            new BoundedChannelOptions(Math.Max(1000, _options.PersistenceQueueCapacity))
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            _ => metrics.PersistDropped());
    }

    public int QueueLength => _channel.Reader.Count;

    public void Enqueue(in ReadingRow row) => _channel.Writer.TryWrite(row);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var writer = new SqliteReadingWriter(_db.ConnectionString);
        var batch = new List<ReadingRow>(_options.PersistenceBatchSize);
        var reader = _channel.Reader;

        try
        {
            while (await reader.WaitToReadAsync(stoppingToken))
            {
                // Biriktirme penceresi: birkaç yüz ms bekleyip toplu yaz (fsync sayısını azaltır).
                await Task.Delay(_options.PersistenceFlushIntervalMs, stoppingToken);
                do
                {
                    batch.Clear();
                    while (batch.Count < _options.PersistenceBatchSize && reader.TryRead(out var row)) batch.Add(row);
                    Flush(writer, batch);
                } while (reader.Count >= _options.PersistenceBatchSize);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            // Kapanış: kuyrukta kalanları yaz.
            batch.Clear();
            while (reader.TryRead(out var row)) batch.Add(row);
            Flush(writer, batch);
            _logger.LogInformation("Kalıcı yazma servisi durdu; son {Count} satır yazıldı.", batch.Count);
        }
    }

    private void Flush(SqliteReadingWriter writer, List<ReadingRow> batch)
    {
        if (batch.Count == 0) return;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                _metrics.Persisted(writer.Write(batch));
                return;
            }
            catch (Exception ex) when (attempt == 1)
            {
                _logger.LogWarning(ex, "Toplu yazma başarısız, tekrar denenecek ({Count} satır)", batch.Count);
                Thread.Sleep(200);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Toplu yazma ikinci denemede de başarısız; {Count} satır atlandı", batch.Count);
            }
        }
    }
}
