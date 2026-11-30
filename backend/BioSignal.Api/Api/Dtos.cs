using BioSignal.Api.Domain;

namespace BioSignal.Api.Api;

public sealed record SensorStatusDto(
    int Id,
    string Key,
    SensorType Type,
    string State,
    double LatencyMs,
    double? LastSeenMs);

/// <summary>Bir hastanın canlı özeti — 500 ms'de bir SignalR "vitals" çerçevesiyle gönderilir.</summary>
public sealed record PatientLiveDto(
    int Id,
    float? Hr,
    float? SpO2,
    float? Temp,
    float? Rr,
    double? EcgHr,
    string Status,
    int ActiveAlerts,
    AlertSeverity? MaxSeverity,
    IReadOnlyList<SensorStatusDto> Sensors);

public sealed record SensorDto(
    int Id,
    string Key,
    SensorType Type,
    string Label,
    string Unit,
    int IntervalMs,
    bool Enabled,
    string Model);

public sealed record PatientDto(
    int Id,
    string Code,
    string Name,
    string Bed,
    string Ward,
    int Age,
    PatientScenario Scenario,
    string ScenarioLabel,
    bool IsDemo,
    long CreatedAtMs,
    IReadOnlyList<SensorDto> Sensors,
    PatientLiveDto? Live);

public sealed record CreatePatientRequest(
    string? Name,
    string? Bed,
    string? Ward,
    int? Age,
    PatientScenario Scenario,
    List<SensorType>? Sensors);

public sealed record ScenarioRequest(PatientScenario Scenario);

public sealed record SensorToggleRequest(bool Enabled);

public sealed record AddSensorRequest(SensorType Type);

public sealed record FleetRequest(int Size);

public sealed record FleetResult(int Before, int After, int Added, int Removed);

public sealed record LinkDisconnectRequest(bool Disconnected);

public sealed record ProcessingLoadRequest(int Microseconds);

public sealed record SensorRuntimeDto(
    int SensorId,
    string SensorKey,
    int PatientId,
    string PatientName,
    string Bed,
    SensorType Type,
    int IntervalMs,
    double RateHz,
    bool Enabled,
    bool LoopRunning,
    long Sequence,
    long Produced,
    double LastProducedAtMs,
    long Received,
    double LastReceivedAtMs,
    double LastLatencyMs,
    double EwmaLatencyMs,
    long Missing,
    long OutOfOrder,
    long Duplicates,
    string Link,
    long LinkDropped,
    string State);

public sealed record ScenarioInfo(PatientScenario Id, string Label, double HeartRate, double SpO2, double Temperature, double Respiration);

public sealed record SensorTypeInfo(SensorType Id, string Label, string Unit, int IntervalMs, string Model);

public sealed record SystemInfoDto(
    string Version,
    int ProcessorCount,
    string Runtime,
    string Os,
    int IngestCapacity,
    int Partitions,
    int PartitionCapacity,
    int PersistQueueCapacity,
    int EcgSampleRateHz,
    int MaxPatients,
    double StartedAtMs,
    string DatabasePath,
    IReadOnlyList<ScenarioInfo> Scenarios,
    IReadOnlyList<SensorTypeInfo> SensorTypes);
