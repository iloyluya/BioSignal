namespace BioSignal.Api.Domain;

/// <summary>Çalışma zamanına (sensör motoru) aktarılan değişmez hasta tanımı.</summary>
public sealed record PatientDescriptor(
    int Id,
    string Code,
    string Name,
    string Bed,
    string Ward,
    int Age,
    PatientScenario Scenario,
    IReadOnlyList<SensorDescriptor> Sensors);

public sealed record SensorDescriptor(int Id, string Key, SensorType Type, int IntervalMs, bool Enabled);
