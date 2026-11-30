using System.Text.Json;

namespace BioSignal.Api.Infrastructure;

public class ApiException : Exception
{
    public ApiException(int status, string message) : base(message) => Status = status;
    public int Status { get; }
}

public sealed class NotFoundException : ApiException
{
    public NotFoundException(string message) : base(StatusCodes.Status404NotFound, message) { }
}

public sealed class BadRequestException : ApiException
{
    public BadRequestException(string message) : base(StatusCodes.Status400BadRequest, message) { }
}

/// <summary>
/// Tüm API hatalarını tek tip JSON'a çevirir: <c>{ "error": "...", "traceId": "..." }</c>.
/// Beklenmeyen hatalarda iç ayrıntı istemciye sızdırılmaz, günlüğe yazılır.
/// </summary>
public sealed class ErrorHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _logger;

    public ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // İstemci bağlantıyı kapattı — yanıt yazılamaz, hata değil.
        }
        catch (ApiException ex)
        {
            await WriteAsync(context, ex.Status, ex.Message);
        }
        catch (BadHttpRequestException ex)
        {
            await WriteAsync(context, StatusCodes.Status400BadRequest, "İstek gövdesi okunamadı: " + ex.Message);
        }
        catch (JsonException)
        {
            await WriteAsync(context, StatusCodes.Status400BadRequest, "Geçersiz JSON.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "İşlenmeyen hata: {Method} {Path}", context.Request.Method, context.Request.Path);
            await WriteAsync(context, StatusCodes.Status500InternalServerError, "Sunucu hatası oluştu. Ayrıntılar sunucu günlüğündedir.");
        }
    }

    private static async Task WriteAsync(HttpContext context, int status, string message)
    {
        if (context.Response.HasStarted) return;
        context.Response.Clear();
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error = message, traceId = context.TraceIdentifier });
    }
}
