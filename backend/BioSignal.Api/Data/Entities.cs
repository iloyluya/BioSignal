using BioSignal.Api.Domain;

namespace BioSignal.Api.Data;

/// <summary>Sanal hasta. Tüm hastalar simülasyondur; gerçek kişi verisi içermez.</summary>
public sealed class Patient
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Bed { get; set; } = "";
    public string Ward { get; set; } = "";
    public int Age { get; set; }
    public PatientScenario Scenario { get; set; }

    /// <summary>Sistem tarafından otomatik oluşturulan örnek/filo hastası.</summary>
    public bool IsDemo { get; set; }

    public bool IsActive { get; set; } = true;
    public long CreatedAtMs { get; set; }
    public long? DischargedAtMs { get; set; }

    public List<SensorDevice> Sensors { get; set; } = new();
}

public sealed class SensorDevice
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient? Patient { get; set; }
    public string SensorKey { get; set; } = "";
    public SensorType Type { get; set; }
    public int IntervalMs { get; set; }
    public bool Enabled { get; set; } = true;
    public bool IsRemoved { get; set; }
    public string Model { get; set; } = "";
    public long CreatedAtMs { get; set; }
}

/// <summary>
/// Kalıcı ölçüm satırı. Zaman damgaları Unix milisaniye (INTEGER) olarak tutulur:
/// aralık sorguları ve gruplama SQLite'ta tamsayı aritmetiğiyle hızlı çalışır.
/// </summary>
public sealed class VitalReading
{
    public long Id { get; set; }
    public int PatientId { get; set; }
    public int SensorId { get; set; }
    public SensorType Type { get; set; }
    public double Value { get; set; }
    public long Sequence { get; set; }
    public long ProducedAtMs { get; set; }
    public long ReceivedAtMs { get; set; }
    public long ProcessedAtMs { get; set; }
    public bool IsSeed { get; set; }
}

public sealed class AlertRecord
{
    public string Id { get; set; } = "";
    public int PatientId { get; set; }
    public string PatientName { get; set; } = "";
    public string Bed { get; set; } = "";
    public int? SensorId { get; set; }
    public string? SensorKey { get; set; }
    public AlertType Type { get; set; }
    public AlertSeverity Severity { get; set; }
    public string Category { get; set; } = "vital";
    public string Message { get; set; } = "";
    public double Value { get; set; }
    public double Threshold { get; set; }
    public long RaisedAtMs { get; set; }
    public long? ResolvedAtMs { get; set; }
    public long? AcknowledgedAtMs { get; set; }
    public bool IsSeed { get; set; }
}
