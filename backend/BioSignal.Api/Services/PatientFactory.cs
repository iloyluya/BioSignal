using System.Globalization;
using BioSignal.Api.Data;
using BioSignal.Api.Domain;

namespace BioSignal.Api.Services;

/// <summary>Sanal hasta ve sensör kayıtlarının oluşturulması (örnek veri ve filo modu ortak kullanır).</summary>
public static class PatientFactory
{
    private static readonly PatientScenario[] DemoScenarios =
    {
        PatientScenario.Normal, PatientScenario.Tachycardia, PatientScenario.Bradycardia, PatientScenario.Hypoxemia,
        PatientScenario.Fever, PatientScenario.Arrhythmia, PatientScenario.Normal, PatientScenario.Normal,
    };

    /// <summary>Filo modunda eklenen hastalar çoğunlukla stabil; bir kısmı senaryolu.</summary>
    public static PatientScenario FleetScenario(int number) => (number % 9) switch
    {
        3 => PatientScenario.Tachycardia,
        5 => PatientScenario.Hypoxemia,
        7 => PatientScenario.Bradycardia,
        8 when number % 2 == 0 => PatientScenario.Fever,
        _ => number % 13 == 0 ? PatientScenario.Arrhythmia : PatientScenario.Normal,
    };

    public static PatientScenario DemoScenario(int number) =>
        number >= 1 && number <= DemoScenarios.Length ? DemoScenarios[number - 1] : FleetScenario(number);

    public static string WardFor(int number) => number switch
    {
        <= 12 => "Yoğun Bakım A",
        <= 24 => "Yoğun Bakım B",
        <= 40 => "Koroner Bakım",
        _ => "Ara Bakım",
    };

    public static string BedFor(int number) => number switch
    {
        <= 12 => $"YB-A{number:00}",
        <= 24 => $"YB-B{number - 12:00}",
        <= 40 => $"KB-{number - 24:00}",
        _ => $"AB-{number - 40:00}",
    };

    public static string CodeFor(int number) => $"SH-{number.ToString("000", CultureInfo.InvariantCulture)}";

    public static int NumberFromCode(string code) =>
        code.StartsWith("SH-", StringComparison.Ordinal) && int.TryParse(code.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public static Patient Create(int number, string? name, string? bed, string? ward, int? age, PatientScenario scenario,
        IEnumerable<SensorType> sensors, bool isDemo, long nowMs)
    {
        var code = CodeFor(number);
        var rng = new Random(number * 31 + 7);
        var p = new Patient
        {
            Code = code,
            Name = string.IsNullOrWhiteSpace(name) ? $"Sanal Hasta {number:00}" : name.Trim(),
            Bed = string.IsNullOrWhiteSpace(bed) ? BedFor(number) : bed.Trim(),
            Ward = string.IsNullOrWhiteSpace(ward) ? WardFor(number) : ward.Trim(),
            Age = age ?? rng.Next(24, 88),
            Scenario = scenario,
            IsDemo = isDemo,
            IsActive = true,
            CreatedAtMs = nowMs,
        };
        foreach (var type in sensors.Distinct().OrderBy(t => t))
            p.Sensors.Add(NewSensor(code, type, 1, nowMs));
        return p;
    }

    /// <summary>Sensör anahtarı: <c>ECG-SH004</c>; aynı tür yeniden eklenirse <c>ECG-SH004-2</c>.</summary>
    public static SensorDevice NewSensor(string patientCode, SensorType type, int generation, long nowMs) => new()
    {
        SensorKey = $"{SensorCatalog.Prefix(type)}-{patientCode.Replace("-", "")}" + (generation > 1 ? $"-{generation}" : ""),
        Type = type,
        IntervalMs = SensorCatalog.DefaultIntervalMs(type),
        Enabled = true,
        Model = SensorCatalog.Model(type),
        CreatedAtMs = nowMs,
    };
}
