using System.Threading.Channels;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Pipeline;

/// <summary>
/// Tüketici tarafı: alım kanalını okuyan tek dağıtıcı + N paralel işleme bölümü.
/// <code>
///   sensörler ──► ağ simülatörü ──► [alım kanalı, DropOldest] ──► dağıtıcı ──┬─► [bölüm 0, Wait] ─► işleyici 0
///                                                                             ├─► [bölüm 1, Wait] ─► işleyici 1
///                                                                             └─► ...
/// </code>
/// <list type="bullet">
/// <item><b>Bölümleme (partitioning):</b> <c>hastaId mod N</c> — aynı hastanın paketleri hep aynı
/// bölüme gider. Bu, hasta içi sırayı korur ve hasta durumunda yarış durumunu yapısal olarak önler.
/// Farklı hastalar ise gerçekten paralel işlenir.</item>
/// <item><b>Geri basınç (back-pressure):</b> Bölüm kanalları <see cref="BoundedChannelFullMode.Wait"/>
/// modundadır. Bir bölüm yavaşlarsa dağıtıcı <c>await WriteAsync</c> ile bekler, alım kanalı dolar ve
/// en eski paketler orada düşer. Bellek kullanımı her koşulda sınırlıdır.</item>
/// </list>
/// </summary>
public sealed class PacketDispatcher : BackgroundService
{
    private readonly IngestChannel _ingest;
    private readonly PacketProcessor _processor;
    private readonly PipelineMetrics _metrics;
    private readonly ILogger<PacketDispatcher> _logger;
    private readonly Channel<SensorPacket>[] _partitions;
    private long _lastErrorLogTicks;

    public PacketDispatcher(IngestChannel ingest, PacketProcessor processor, PipelineMetrics metrics,
        IOptions<SimulationOptions> options, ILogger<PacketDispatcher> logger)
    {
        _ingest = ingest;
        _processor = processor;
        _metrics = metrics;
        _logger = logger;
        var o = options.Value;
        var count = Math.Clamp(o.ProcessingPartitions, 1, 64);
        PartitionCapacity = Math.Max(16, o.PartitionChannelCapacity);
        _partitions = new Channel<SensorPacket>[count];
        for (var i = 0; i < count; i++)
        {
            _partitions[i] = Channel.CreateBounded<SensorPacket>(new BoundedChannelOptions(PartitionCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
            });
        }
    }

    public int PartitionCount => _partitions.Length;

    public int[] PartitionDepths()
    {
        var d = new int[_partitions.Length];
        for (var i = 0; i < d.Length; i++) d[i] = _partitions[i].Reader.Count;
        return d;
    }

    public int PartitionCapacity { get; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var workers = new Task[_partitions.Length];
        for (var i = 0; i < workers.Length; i++)
        {
            var index = i;
            // LongRunning değil: işleyici döngüsü await ile beklediği için havuz iş parçacığı yeterli.
            workers[i] = Task.Run(() => WorkerAsync(index, _partitions[index].Reader, stoppingToken), CancellationToken.None);
        }

        try
        {
            var reader = _ingest.Reader;
            while (await reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                while (reader.TryRead(out var packet))
                {
                    var target = _partitions[(packet.PatientId & int.MaxValue) % _partitions.Length].Writer;
                    if (!target.TryWrite(packet))
                    {
                        _metrics.BackPressureWait();
                        await target.WriteAsync(packet, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            foreach (var p in _partitions) p.Writer.TryComplete();
            await Task.WhenAll(workers).ConfigureAwait(false);
            // Kalan paketlerin tamponlarını iade et.
            while (_ingest.Reader.TryRead(out var left)) left.Release();
        }
    }

    private async Task WorkerAsync(int index, ChannelReader<SensorPacket> reader, CancellationToken ct)
    {
        try
        {
            await foreach (var packet in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    _processor.Process(packet, index);
                }
                catch (Exception ex)
                {
                    _metrics.ProcessingError();
                    // Hata günlüğünü saniyede en fazla bir kez yaz (log fırtınasını önle).
                    var now = Environment.TickCount64;
                    if (now - Interlocked.Read(ref _lastErrorLogTicks) > 1000)
                    {
                        Interlocked.Exchange(ref _lastErrorLogTicks, now);
                        _logger.LogError(ex, "Bölüm {Partition}: paket işlenemedi ({Sensor} #{Seq})", index, packet.SensorKey, packet.Sequence);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            while (reader.TryRead(out var left)) left.Release();
        }
    }
}
