namespace BioSignal.Api.Domain;

/// <summary>Sensör türlerinin varsayılan üretim periyotları, birimleri ve etiketleri.</summary>
public static class SensorCatalog
{
    public const int EcgSampleRateHz = 250;

    public static readonly SensorType[] All =
        { SensorType.Ecg, SensorType.HeartRate, SensorType.SpO2, SensorType.Temperature, SensorType.Respiration };

    /// <summary>Sensörün paket üretim periyodu (ms). EKG her 40 ms'de ~10 örneklik paket gönderir.</summary>
    public static int DefaultIntervalMs(SensorType type) => type switch
    {
        SensorType.Ecg => 40,
        SensorType.HeartRate => 1000,
        SensorType.SpO2 => 1000,
        SensorType.Respiration => 2000,
        SensorType.Temperature => 5000,
        _ => 1000,
    };

    public static string Prefix(SensorType type) => type switch
    {
        SensorType.Ecg => "ECG",
        SensorType.HeartRate => "HR",
        SensorType.SpO2 => "SPO2",
        SensorType.Temperature => "TEMP",
        SensorType.Respiration => "RESP",
        _ => "SNS",
    };

    public static string Unit(SensorType type) => type switch
    {
        SensorType.Ecg => "mV",
        SensorType.HeartRate => "bpm",
        SensorType.SpO2 => "%",
        SensorType.Temperature => "°C",
        SensorType.Respiration => "/dk",
        _ => "",
    };

    public static string Label(SensorType type) => type switch
    {
        SensorType.Ecg => "EKG",
        SensorType.HeartRate => "Nabız",
        SensorType.SpO2 => "SpO₂",
        SensorType.Temperature => "Sıcaklık",
        SensorType.Respiration => "Solunum",
        _ => type.ToString(),
    };

    public static string Model(SensorType type) => type switch
    {
        SensorType.Ecg => "VS-ECG3 (sanal, 3 derivasyon)",
        SensorType.HeartRate => "VS-PULSE (sanal)",
        SensorType.SpO2 => "VS-OXI (sanal pulse oksimetre)",
        SensorType.Temperature => "VS-TEMP (sanal termistör)",
        SensorType.Respiration => "VS-RESP (sanal empedans)",
        _ => "VS",
    };
}
