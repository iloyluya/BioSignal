using System.Threading.Channels;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Metrics;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Pipeline;

/// <summary>
/// Ağdan gelen tüm paketlerin yazıldığı sınırlı (bounded) alım tamponu — üretici/tüketici
/// mimarisinin giriş noktası.
/// <para>
/// <see cref="BoundedChannelFullMode.DropOldest"/>: tampon dolduğunda üreticiler (sensörler)
/// asla bloklanmaz; en eski paket atılır. Gerçek zamanlı izlemede eski veri yerine yeni veriyi
/// tutmak doğru tercihtir. Düşürülen her paket <c>itemDropped</c> geri çağırımıyla sayılır ve
/// kiraladığı bellek havuza iade edilir.
/// </para>
/// </summary>
public sealed class IngestChannel
{
    private readonly Channel<SensorPacket> _channel;

    public IngestChannel(IOptions<SimulationOptions> options, PipelineMetrics metrics)
        : this(options.Value.IngestChannelCapacity, metrics) { }

    public IngestChannel(int capacity, PipelineMetrics metrics)
    {
        Capacity = capacity;
        _channel = Channel.CreateBounded<SensorPacket>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,      // tek dağıtıcı okur
                SingleWriter = false,     // ağ simülatörü + doğrudan teslimler yazar
                AllowSynchronousContinuations = false,
            },
            dropped =>
            {
                metrics.IngestDropped();
                dropped.Release();
            });
    }

    public int Capacity { get; }
    public ChannelWriter<SensorPacket> Writer => _channel.Writer;
    public ChannelReader<SensorPacket> Reader => _channel.Reader;
    public int Count => _channel.Reader.Count;
}
