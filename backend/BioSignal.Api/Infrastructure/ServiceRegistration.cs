using BioSignal.Api.Alerts;
using BioSignal.Api.Data;
using BioSignal.Api.Metrics;
using BioSignal.Api.Network;
using BioSignal.Api.Persistence;
using BioSignal.Api.Pipeline;
using BioSignal.Api.Realtime;
using BioSignal.Api.Services;
using BioSignal.Api.Simulation;
using BioSignal.Api.State;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BioSignal.Api.Infrastructure;

public static class ServiceRegistration
{
    /// <summary>
    /// Web'den bağımsız çekirdek boru hattı: ağ simülatörü → alım kanalı → dağıtıcı/işleyiciler →
    /// canlı durum + uyarılar + metrikler. Yük testi konsolu da aynı kaydı kullanır.
    /// </summary>
    public static IServiceCollection AddBioSignalCore(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock>(SystemClock.Instance);
        services.AddSingleton<PipelineMetrics>();
        services.AddSingleton<IngestChannel>();
        services.AddSingleton<LiveStateStore>();
        services.AddSingleton<PacketTap>();
        services.AddSingleton<ProcessingLoad>();
        services.AddSingleton(sp => new AlertThresholdStore(
            sp.GetService<IOptions<AlertThresholds>>()?.Value ?? new AlertThresholds()));
        services.AddSingleton<AlertEngine>();
        services.AddSingleton<PacketProcessor>();
        services.TryAddSingleton<IReadingSink, NullReadingSink>();
        services.TryAddSingleton<IAlertSink, InMemoryAlertSink>();
        services.TryAddSingleton<IMetricsPublisher, NullMetricsPublisher>();

        // Aynı örnek hem servis olarak enjekte edilir hem de barındırılan servis olarak çalışır.
        services.AddSingleton<NetworkFaultSimulator>();
        services.AddSingleton<IPacketTransport>(sp => sp.GetRequiredService<NetworkFaultSimulator>());
        services.AddSingleton<PacketDispatcher>();
        services.AddSingleton<MetricsSampler>();
        return services;
    }

    /// <summary>Barındırılan servisler — başlatma sırası kayıt sırasıdır (tüketiciler üreticilerden önce).</summary>
    public static IServiceCollection AddBioSignalHostedPipeline(this IServiceCollection services)
    {
        services.AddHostedService(sp => sp.GetRequiredService<PacketDispatcher>());
        services.AddHostedService(sp => sp.GetRequiredService<NetworkFaultSimulator>());
        services.AddSingleton<AlertWatchdog>();
        services.AddHostedService(sp => sp.GetRequiredService<AlertWatchdog>());
        services.AddHostedService(sp => sp.GetRequiredService<MetricsSampler>());
        return services;
    }

    public static IServiceCollection AddBioSignalWeb(this IServiceCollection services)
    {
        services.AddSingleton<DatabaseLocation>();
        services.AddDbContext<BioSignalDbContext>((sp, o) =>
            o.UseSqlite(sp.GetRequiredService<DatabaseLocation>().ConnectionString));

        // Kalıcı yazma ve uyarı dağıtımı: arayüz (sink) + barındırılan servis aynı tekil örnek.
        services.AddSingleton<ReadingPersistenceService>();
        services.AddSingleton<IReadingSink>(sp => sp.GetRequiredService<ReadingPersistenceService>());
        services.AddSingleton<AlertDispatchService>();
        services.AddSingleton<IAlertSink>(sp => sp.GetRequiredService<AlertDispatchService>());
        services.AddSingleton<IMetricsPublisher, SignalRMetricsPublisher>();

        services.AddBioSignalCore();

        services.AddSingleton<WatchRegistry>();
        services.AddSingleton<LiveViewBuilder>();
        services.AddSingleton<HistoryRepository>();
        services.AddSingleton<SensorEngine>();
        services.AddSingleton<LiveBroadcaster>();
        services.AddSingleton<RetentionService>();
        services.AddScoped<PatientService>();
        services.AddScoped<DemoDataSeeder>();

        services.AddHostedService(sp => sp.GetRequiredService<ReadingPersistenceService>());
        services.AddHostedService(sp => sp.GetRequiredService<AlertDispatchService>());
        services.AddBioSignalHostedPipeline();
        services.AddHostedService(sp => sp.GetRequiredService<LiveBroadcaster>());
        services.AddHostedService(sp => sp.GetRequiredService<SensorEngine>());   // üreticiler en son başlar
        services.AddHostedService(sp => sp.GetRequiredService<RetentionService>());
        return services;
    }
}
