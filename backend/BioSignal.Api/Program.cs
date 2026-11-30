using System.Text.Json.Serialization;
using BioSignal.Api.Api;
using BioSignal.Api.Infrastructure;
using BioSignal.Api.Realtime;
using BioSignal.Api.Services;

// BioSignal — Gerçek Zamanlı Hasta İzleme & Sensör Zekâsı (EĞİTİM AMAÇLI SİMÜLASYON)
// Tüm hastalar, sensörler ve ölçümler sanaldır. Hiçbir çıktı tıbbi teşhis ya da klinik karar değildir.

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<SimulationOptions>(builder.Configuration.GetSection(SimulationOptions.Section));
builder.Services.Configure<AlertThresholds>(builder.Configuration.GetSection(AlertThresholds.Section));
builder.Services.AddBioSignalWeb();

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR(o =>
    {
        o.MaximumReceiveMessageSize = 64 * 1024;
        o.KeepAliveInterval = TimeSpan.FromSeconds(10);
    })
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "BioSignal API", Version = "v1",
    Description = "Eğitim amaçlı simüle hasta izleme API'si — tıbbi kullanım için değildir." }));

// Kapanışta barındırılan servislerin kuyruklarını boşaltmasına süre tanı.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services);

app.UseMiddleware<ErrorHandlingMiddleware>();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers.XFrameOptions = "DENY";
    await next();
});

app.UseSwagger();
app.UseSwaggerUI(c => c.DocumentTitle = "BioSignal API");

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapBioSignalApi();
app.MapHub<MonitorHub>("/hubs/monitor");

// Bilinmeyen /api yolları SPA'ya düşmesin, JSON 404 dönsün.
app.Map("/api/{**rest}", (HttpContext ctx) =>
    Results.Json(new { error = $"Uç nokta bulunamadı: {ctx.Request.Path}" }, statusCode: 404));
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>WebApplicationFactory tabanlı entegrasyon testleri için.</summary>
public partial class Program;
