using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BioSignal.Api.Data;
using BioSignal.Api.Domain;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Persistence;
using BioSignal.Api.Pipeline;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BioSignal.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "biosignal-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch { /* dosya kilidi — önemli değil */ }
    }
}

internal sealed class TestEnv : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Test";
    public string ApplicationName { get; set; } = "BioSignal.Tests";
    public string ContentRootPath { get; set; } = "";
    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
}

public class PersistenceTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly DatabaseLocation _db;

    public PersistenceTests()
    {
        _db = new DatabaseLocation(Options.Create(new SimulationOptions { DataDirectory = _dir.Path }), new TestEnv());
        using var ctx = new BioSignalDbContext(new DbContextOptionsBuilder<BioSignalDbContext>().UseSqlite(_db.ConnectionString).Options);
        ctx.Database.Migrate();
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Migration_CreatesExpectedTablesAndIndexes()
    {
        using var conn = new SqliteConnection(_db.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table','index')";
        var names = new List<string>();
        using (var r = cmd.ExecuteReader()) while (r.Read()) names.Add(r.GetString(0));
        Assert.Contains("Patients", names);
        Assert.Contains("Sensors", names);
        Assert.Contains("VitalReadings", names);
        Assert.Contains("Alerts", names);
        Assert.Contains("IX_VitalReadings_PatientId_Type_ProducedAtMs", names);
        Assert.Contains("__EFMigrationsHistory", names);
    }

    [Fact]
    public async Task BatchWriter_And_HistoryQuery_BucketsCorrectly()
    {
        const long t0 = 1_800_000_000_000;
        var rows = new List<ReadingRow>();
        for (var i = 0; i < 600; i++)   // 10 dakika, 1 Hz
        {
            rows.Add(new ReadingRow(1, 10, SensorType.HeartRate, 60 + i % 20, i, t0 + i * 1000, t0 + i * 1000 + 5, t0 + i * 1000 + 6));
            rows.Add(new ReadingRow(1, 11, SensorType.SpO2, 97, i, t0 + i * 1000, t0 + i * 1000 + 5, t0 + i * 1000 + 6));
        }
        rows.Add(new ReadingRow(2, 20, SensorType.HeartRate, 200, 1, t0, t0, t0));   // başka hasta — gelmemeli

        using (var writer = new SqliteReadingWriter(_db.ConnectionString)) Assert.Equal(rows.Count, writer.Write(rows));

        var repo = new HistoryRepository(_db);
        var result = await repo.QueryAsync(1, t0, t0 + 600_000, new[] { SensorType.HeartRate }, maxPoints: 60, CancellationToken.None);
        Assert.Equal(10_000, result.BucketMs);
        var hr = Assert.Single(result.Series);
        Assert.Equal(60, hr.Points.Count);
        Assert.Equal(600, hr.Points.Sum(p => p.N));
        Assert.All(hr.Points, p => Assert.InRange(p.Min, 60, 79));
        Assert.Equal(69.5, hr.Points.Average(p => p.Avg), 0);

        var bounds = await repo.BoundsAsync(1, CancellationToken.None);
        Assert.Equal(t0, bounds.FirstMs);
        Assert.Equal(1200, bounds.Rows);
    }

    [Fact]
    public async Task CsvExport_StreamsAllRows_WithHeaderAndInvariantFormat()
    {
        const long t0 = 1_800_000_000_000;
        using (var writer = new SqliteReadingWriter(_db.ConnectionString))
            writer.Write(Enumerable.Range(0, 2500).Select(i => new ReadingRow(1, 1, SensorType.Temperature, 36.7f, i, t0 + i * 1000, t0 + i * 1000 + 42, t0 + i * 1000 + 43)).ToList());

        var repo = new HistoryRepository(_db);
        using var ms = new MemoryStream();
        var count = await repo.ExportCsvAsync(ms, 1, t0, t0 + 10_000_000, new[] { SensorType.Temperature }, CancellationToken.None);
        Assert.Equal(2500, count);

        var lines = Encoding.UTF8.GetString(ms.ToArray()).TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("# BioSignal", lines[0]);
        Assert.StartsWith("patient_code,", lines[1]);
        Assert.Equal(2502, lines.Length);
        Assert.Contains(",36.7,", lines[2]);       // ondalık ayırıcı her kültürde nokta
        Assert.Contains(",42,live", lines[2]);     // gecikme ve kaynak sütunları
    }

    [Theory]
    [InlineData("normal", "normal")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=1+2", "'=1+2")]
    public void CsvEscape_HandlesSeparatorsQuotesAndFormulaInjection(string input, string expected) =>
        Assert.Equal(expected, HistoryRepository.Csv(input));
}

/// <summary>Gerçek ASP.NET Core uygulamasını (DI, migration, hosted servisler, uç noktalar) uçtan uca çalıştırır.</summary>
public class ApiIntegrationTests : IClassFixture<ApiIntegrationTests.Factory>
{
    public sealed class Factory : WebApplicationFactory<Program>
    {
        private readonly TempDir _dir = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Simulation:DataDirectory", _dir.Path);
            builder.UseSetting("Simulation:InitialPatients", "3");
            builder.UseSetting("Simulation:SeedHistoryHours", "1");
            builder.UseSetting("Simulation:SeedHistoryStepSeconds", "30");
            builder.UseEnvironment("Test");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            _dir.Dispose();
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly HttpClient _http;

    public ApiIntegrationTests(Factory f) => _http = f.CreateClient();

    private sealed record PatientRow(int Id, string Code, string Name, PatientScenario Scenario, List<SensorRow> Sensors, LiveRow? Live);
    private sealed record SensorRow(int Id, string Key, SensorType Type, bool Enabled);
    private sealed record LiveRow(int Id, string Status, float? Hr);

    [Fact]
    public async Task SeededPatients_AreListed_WithSensors_AndLiveDataArrives()
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        List<PatientRow> patients;
        do
        {
            patients = (await _http.GetFromJsonAsync<List<PatientRow>>("/api/patients", Json))!;
            if (patients.Where(p => p.Code is "SH-001" or "SH-002" or "SH-003").All(p => p.Live?.Hr is not null)) break;
            await Task.Delay(250);
        } while (DateTime.UtcNow < deadline);

        Assert.True(patients.Count >= 3);
        var p1 = patients.First(p => p.Code == "SH-001");
        Assert.Equal(5, p1.Sensors.Count);
        Assert.NotNull(p1.Live?.Hr);   // sensör motoru → ağ → kanal → işleyici → canlı durum zinciri çalışıyor
    }

    [Fact]
    public async Task CreatePatient_ChangeScenario_ToggleSensor_Discharge()
    {
        var res = await _http.PostAsJsonAsync("/api/patients",
            new { name = "Test Hasta", age = 40, scenario = "Bradycardia", sensors = new[] { "Ecg", "HeartRate" } }, Json);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = (await res.Content.ReadFromJsonAsync<PatientRow>(Json))!;
        Assert.Equal(2, created.Sensors.Count);
        Assert.Equal(PatientScenario.Bradycardia, created.Scenario);

        var updated = await (await _http.PutAsJsonAsync($"/api/patients/{created.Id}/scenario", new { scenario = "Tachycardia" }, Json))
            .Content.ReadFromJsonAsync<PatientRow>(Json);
        Assert.Equal(PatientScenario.Tachycardia, updated!.Scenario);

        var hr = created.Sensors.First(s => s.Type == SensorType.HeartRate);
        var toggled = await (await _http.PutAsJsonAsync($"/api/patients/{created.Id}/sensors/{hr.Id}", new { enabled = false }, Json))
            .Content.ReadFromJsonAsync<PatientRow>(Json);
        Assert.False(toggled!.Sensors.First(s => s.Id == hr.Id).Enabled);

        var dup = await _http.PostAsJsonAsync($"/api/patients/{created.Id}/sensors", new { type = "Ecg" }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"/api/patients/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"/api/patients/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Validation_Errors_Return400_WithTurkishMessage()
    {
        var res = await _http.PostAsJsonAsync("/api/fleet", new { size = 500 }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("Filo boyutu", await res.Content.ReadAsStringAsync());

        var bad = await _http.PutAsJsonAsync("/api/network", new { baseLatencyMs = -5 }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var thr = await _http.PutAsJsonAsync("/api/alerts/thresholds", new AlertThresholds { SpO2Critical = 95, SpO2Warning = 90 }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, thr.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/yok-boyle-bir-sey")).StatusCode);
    }

    [Fact]
    public async Task SeededHistory_IsQueryable_AndExportableAsCsv()
    {
        var patients = (await _http.GetFromJsonAsync<List<PatientRow>>("/api/patients?live=false", Json))!;
        var id = patients.First(p => p.Code == "SH-001").Id;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        using var doc = JsonDocument.Parse(await _http.GetStringAsync($"/api/history?patientId={id}&fromMs={now - 3_600_000}&toMs={now}&types=HeartRate,SpO2"));
        var series = doc.RootElement.GetProperty("series");
        Assert.Equal(2, series.GetArrayLength());
        Assert.True(series[0].GetProperty("points").GetArrayLength() > 50);

        var csv = await _http.GetAsync($"/api/history/export.csv?patientId={id}&fromMs={now - 3_600_000}&toMs={now}&types=HeartRate");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.Contains("SH-001", text);
        Assert.True(text.Split('\n').Length > 100);
    }

    [Fact]
    public async Task NetworkPresets_Metrics_AndSensorTable()
    {
        var res = await _http.PostAsync("/api/network/presets/hospital-wifi", null);
        res.EnsureSuccessStatusCode();
        Assert.Contains("hospital-wifi", await res.Content.ReadAsStringAsync());
        (await _http.PostAsync("/api/network/presets/ideal", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync("/api/network/presets/yok", null)).StatusCode);

        await Task.Delay(1500);
        using var metrics = JsonDocument.Parse(await _http.GetStringAsync("/api/metrics/current"));
        Assert.True(metrics.RootElement.GetProperty("activeSensors").GetInt32() >= 15);

        using var sensors = JsonDocument.Parse(await _http.GetStringAsync("/api/sensors"));
        Assert.True(sensors.RootElement.GetArrayLength() >= 15);
        using var info = JsonDocument.Parse(await _http.GetStringAsync("/api/system/info"));
        Assert.Equal(6, info.RootElement.GetProperty("scenarios").GetArrayLength());
    }
}
