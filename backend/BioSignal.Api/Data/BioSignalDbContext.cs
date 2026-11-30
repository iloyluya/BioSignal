using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BioSignal.Api.Data;

public sealed class BioSignalDbContext : DbContext
{
    public BioSignalDbContext(DbContextOptions<BioSignalDbContext> options) : base(options) { }

    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<SensorDevice> Sensors => Set<SensorDevice>();
    public DbSet<VitalReading> VitalReadings => Set<VitalReading>();
    public DbSet<AlertRecord> Alerts => Set<AlertRecord>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Patient>(e =>
        {
            e.Property(x => x.Code).HasMaxLength(16).IsRequired();
            e.Property(x => x.Name).HasMaxLength(80).IsRequired();
            e.Property(x => x.Bed).HasMaxLength(16);
            e.Property(x => x.Ward).HasMaxLength(48);
            e.Property(x => x.Scenario).HasConversion<string>().HasMaxLength(24);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.IsActive);
            e.HasMany(x => x.Sensors).WithOne(x => x.Patient!).HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SensorDevice>(e =>
        {
            e.Property(x => x.SensorKey).HasMaxLength(32).IsRequired();
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Model).HasMaxLength(64);
            e.HasIndex(x => x.SensorKey).IsUnique();
        });

        b.Entity<VitalReading>(e =>
        {
            // Tür, sorgularda IN (...) ile süzüldüğü için tamsayı olarak saklanır.
            e.Property(x => x.Type).HasConversion<int>();
            // Geçmiş sorgusu: WHERE PatientId = ? AND Type IN (...) AND ProducedAtMs BETWEEN ? AND ?
            e.HasIndex(x => new { x.PatientId, x.Type, x.ProducedAtMs });
            // Saklama süresi temizliği: WHERE ProducedAtMs < ?
            e.HasIndex(x => x.ProducedAtMs);
        });

        b.Entity<AlertRecord>(e =>
        {
            e.Property(x => x.Id).HasMaxLength(32);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Category).HasMaxLength(12);
            e.Property(x => x.Message).HasMaxLength(256);
            e.Property(x => x.PatientName).HasMaxLength(80);
            e.Property(x => x.Bed).HasMaxLength(16);
            e.Property(x => x.SensorKey).HasMaxLength(32);
            e.HasIndex(x => x.RaisedAtMs);
            e.HasIndex(x => new { x.PatientId, x.RaisedAtMs });
        });
    }
}

/// <summary><c>dotnet ef migrations add</c> komutunun uygulamayı başlatmadan bağlam oluşturabilmesi için.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<BioSignalDbContext>
{
    public BioSignalDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<BioSignalDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;
        return new BioSignalDbContext(options);
    }
}
