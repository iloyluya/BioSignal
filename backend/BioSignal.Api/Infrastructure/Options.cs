namespace BioSignal.Api.Infrastructure;

/// <summary>appsettings.json → "Simulation" bölümü.</summary>
public sealed class SimulationOptions
{
    public const string Section = "Simulation";

    /// <summary>Veritabanı ve çalışma dosyalarının klasörü (içerik köküne göreli ya da mutlak).</summary>
    public string DataDirectory { get; set; } = "App_Data";

    /// <summary>İlk çalıştırmada oluşturulacak örnek hasta sayısı.</summary>
    public int InitialPatients { get; set; } = 8;

    public int MaxPatients { get; set; } = 60;

    /// <summary>Ağdan gelen paketlerin yazıldığı sınırlı (bounded) alım kanalının kapasitesi.</summary>
    public int IngestChannelCapacity { get; set; } = 4096;

    /// <summary>Paralel işleme bölümü (partition) sayısı; her bölüm ayrı bir tüketici görevidir.</summary>
    public int ProcessingPartitions { get; set; } = 4;

    public int PartitionChannelCapacity { get; set; } = 512;

    public int EcgBroadcastIntervalMs { get; set; } = 100;
    public int VitalsBroadcastIntervalMs { get; set; } = 500;

    public int PersistenceQueueCapacity { get; set; } = 50_000;
    public int PersistenceBatchSize { get; set; } = 2_000;
    public int PersistenceFlushIntervalMs { get; set; } = 500;

    public int RetentionHours { get; set; } = 24;

    /// <summary>İlk çalıştırmada geçmiş ölçüm üretilsin mi (Historical Data Viewer için örnek veri).</summary>
    public bool SeedHistory { get; set; } = true;
    public int SeedHistoryHours { get; set; } = 6;
    public int SeedHistoryStepSeconds { get; set; } = 10;

    /// <summary>Sensör motoru başlasın mı (entegrasyon testlerinde kapatılabilir).</summary>
    public bool StartSensors { get; set; } = true;
}

/// <summary>
/// Eğitim amaçlı uyarı eşikleri. Klinik karar destek değeri yoktur; yazılım test senaryosudur.
/// Değişmez kayıt (record) olarak tutulur, çalışma zamanında tamamı tek bir referans
/// değişimiyle güncellenir (okuyucular kilitsiz okur).
/// </summary>
public sealed record AlertThresholds
{
    public const string Section = "AlertThresholds";

    public double SpO2Warning { get; init; } = 92;
    public double SpO2Critical { get; init; } = 88;
    public double HeartRateHighWarning { get; init; } = 120;
    public double HeartRateHighCritical { get; init; } = 150;
    public double HeartRateLowWarning { get; init; } = 50;
    public double HeartRateLowCritical { get; init; } = 40;
    public double TemperatureHigh { get; init; } = 38.0;
    public double TemperatureLow { get; init; } = 35.0;
    public double RespirationHigh { get; init; } = 24;
    public double RespirationLow { get; init; } = 8;

    /// <summary>Bu süre boyunca hiç paket gelmezse sensör "kopmuş" sayılır (periyodun 3 katından az olamaz).</summary>
    public double SensorTimeoutMs { get; init; } = 3000;

    /// <summary>Uçtan uca ortalama gecikme bu değeri aşarsa "veri gecikmesi" uyarısı.</summary>
    public double LatencyWarningMs { get; init; } = 1000;

    /// <summary>5 saniyelik pencerede tahmini paket kaybı yüzdesi.</summary>
    public double PacketLossWarningPercent { get; init; } = 10;

    /// <summary>Koşulun uyarıya dönüşmeden önce kesintisiz sürmesi gereken süre (gürültü filtresi).</summary>
    public double ConfirmSeconds { get; init; } = 3;

    /// <summary>Koşul ortadan kalktıktan sonra uyarının kapanması için beklenen süre (histerezis).</summary>
    public double ResolveSeconds { get; init; } = 5;

    public IEnumerable<string> Validate()
    {
        if (SpO2Critical >= SpO2Warning) yield return "SpO₂ kritik eşiği uyarı eşiğinden küçük olmalı.";
        if (HeartRateHighCritical <= HeartRateHighWarning) yield return "Yüksek nabız kritik eşiği uyarı eşiğinden büyük olmalı.";
        if (HeartRateLowCritical >= HeartRateLowWarning) yield return "Düşük nabız kritik eşiği uyarı eşiğinden küçük olmalı.";
        if (HeartRateLowWarning >= HeartRateHighWarning) yield return "Düşük nabız eşiği yüksek nabız eşiğinden küçük olmalı.";
        if (TemperatureLow >= TemperatureHigh) yield return "Sıcaklık alt eşiği üst eşikten küçük olmalı.";
        if (RespirationLow >= RespirationHigh) yield return "Solunum alt eşiği üst eşikten küçük olmalı.";
        if (SensorTimeoutMs is < 500 or > 60_000) yield return "Sensör zaman aşımı 500–60000 ms aralığında olmalı.";
        if (LatencyWarningMs is < 50 or > 60_000) yield return "Gecikme eşiği 50–60000 ms aralığında olmalı.";
        if (PacketLossWarningPercent is <= 0 or > 100) yield return "Paket kaybı eşiği 0–100 aralığında olmalı.";
        if (ConfirmSeconds is < 0 or > 60) yield return "Onay süresi 0–60 sn olmalı.";
        if (ResolveSeconds is < 0 or > 120) yield return "Kapanma süresi 0–120 sn olmalı.";
    }
}

/// <summary>Eşiklerin güncel kopyası — volatile referans, kilitsiz okuma.</summary>
public sealed class AlertThresholdStore
{
    private volatile AlertThresholds _current;

    public AlertThresholdStore(AlertThresholds initial) => _current = initial;

    public AlertThresholds Current => _current;

    public void Update(AlertThresholds next) => _current = next;
}
