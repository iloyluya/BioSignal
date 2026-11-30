namespace BioSignal.Api.Domain;

/// <summary>Sanal sensör türleri.</summary>
public enum SensorType
{
    Ecg,
    HeartRate,
    SpO2,
    Temperature,
    Respiration,
}

/// <summary>Eğitim senaryoları — fizyoloji modelinin yöneldiği hedef değerleri belirler.</summary>
public enum PatientScenario
{
    Normal,
    Tachycardia,
    Bradycardia,
    Hypoxemia,
    Fever,
    Arrhythmia,
}

public enum AlertSeverity
{
    Info,
    Warning,
    Critical,
}

public enum AlertType
{
    LowSpO2,
    Tachycardia,
    Bradycardia,
    Fever,
    Hypothermia,
    Tachypnea,
    Bradypnea,
    SensorDisconnected,
    DataLatency,
    PacketLoss,
}

/// <summary>Bir paketin sıra numarası denetiminden çıkan sonuç.</summary>
public enum SequenceResult
{
    InOrder,
    /// <summary>Beklenenden ileri bir numara geldi; aradaki paketler (şimdilik) kayıp.</summary>
    Gap,
    /// <summary>Daha önce atlanan bir numara sonradan geldi (sırasız teslim).</summary>
    Late,
    /// <summary>Aynı numara ikinci kez geldi.</summary>
    Duplicate,
    /// <summary>Kayan pencerenin (64 paket) gerisinde kalan çok eski paket.</summary>
    TooOld,
}
