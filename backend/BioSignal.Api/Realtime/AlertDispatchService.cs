using System.Threading.Channels;
using BioSignal.Api.Alerts;
using BioSignal.Api.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace BioSignal.Api.Realtime;

/// <summary>
/// Uyarı olaylarının tüketicisi: veritabanına yazar (geçmiş) ve SignalR ile anında yayınlar.
/// <para>
/// Uyarı motoru işleme bölümlerinin içinden çağrılır; orada veritabanı beklenemez. Olaylar
/// sınırsız (unbounded) bir kanala atılır. Uyarı sayısı doğası gereği düşüktür ve hiçbiri
/// kaybedilmemelidir, bu yüzden DropOldest yerine sınırsız kanal seçilmiştir.
/// Birikmiş olaylar tek <c>SaveChanges</c> ile toplu yazılır.
/// </para>
/// </summary>
public sealed class AlertDispatchService : BackgroundService, IAlertSink
{
    private readonly Channel<AlertEvent> _channel = Channel.CreateUnbounded<AlertEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly IServiceScopeFactory _scopes;
    private readonly IHubContext<MonitorHub> _hub;
    private readonly ILogger<AlertDispatchService> _logger;

    public AlertDispatchService(IServiceScopeFactory scopes, IHubContext<MonitorHub> hub, ILogger<AlertDispatchService> logger)
    {
        _scopes = scopes;
        _hub = hub;
        _logger = logger;
    }

    public void Publish(AlertEvent e) => _channel.Writer.TryWrite(e);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var batch = new List<AlertEvent>(64);
        try
        {
            while (await _channel.Reader.WaitToReadAsync(stoppingToken))
            {
                batch.Clear();
                while (batch.Count < 500 && _channel.Reader.TryRead(out var e)) batch.Add(e);

                // Önce yayın: ekrandaki uyarı, disk yazımını beklemesin.
                foreach (var e in batch)
                {
                    try { await _hub.Clients.All.SendAsync("alert", new { kind = e.Kind.ToString(), alert = e.Alert }, stoppingToken); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogWarning(ex, "Uyarı yayını başarısız"); }
                }

                await PersistAsync(batch, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            batch.Clear();
            while (_channel.Reader.TryRead(out var e)) batch.Add(e);
            if (batch.Count > 0) await PersistAsync(batch, CancellationToken.None);
        }
    }

    private async Task PersistAsync(List<AlertEvent> batch, CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BioSignalDbContext>();
            var ids = batch.Select(b => b.Alert.Id).Distinct().ToList();
            var existing = await db.Alerts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

            foreach (var e in batch)
            {
                var a = e.Alert;
                if (!existing.TryGetValue(a.Id, out var rec))
                {
                    rec = new AlertRecord { Id = a.Id };
                    existing[a.Id] = rec;
                    db.Alerts.Add(rec);
                }
                rec.PatientId = a.PatientId;
                rec.PatientName = a.PatientName;
                rec.Bed = a.Bed;
                rec.SensorId = a.SensorId;
                rec.SensorKey = a.SensorKey;
                rec.Type = a.Type;
                rec.Severity = a.Severity;
                rec.Category = a.Category;
                rec.Message = a.Message.Length > 256 ? a.Message[..256] : a.Message;
                rec.Value = a.Value;
                rec.Threshold = a.Threshold;
                rec.RaisedAtMs = (long)a.RaisedAtMs;
                rec.ResolvedAtMs = a.ResolvedAtMs is null ? rec.ResolvedAtMs : (long)a.ResolvedAtMs.Value;
                rec.AcknowledgedAtMs = a.AcknowledgedAtMs is null ? rec.AcknowledgedAtMs : (long)a.AcknowledgedAtMs.Value;
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "{Count} uyarı olayı veritabanına yazılamadı", batch.Count);
        }
    }
}
