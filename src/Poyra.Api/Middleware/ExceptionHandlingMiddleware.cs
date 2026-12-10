using FluentValidation;
using Poyra.SharedKernel.Errors;

namespace Poyra.Api.Middleware;

public sealed class ExceptionHandlingMiddleware(
    RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, IHostEnvironment environment)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ValidationException ex) when (!context.Response.HasStarted)
        {
            await ApiErrorResponse.WriteAsync(context, 400, "validation_failed", "Doğrulama hatası.",
                ex.Errors.Select(e => new { field = e.PropertyName, message = e.ErrorMessage }));
        }
        catch (PoyraException ex) when (!context.Response.HasStarted)
        {
            await ApiErrorResponse.WriteAsync(context, ex.StatusCode, ex.Code, ex.Message);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // İstemci bağlantıyı kapattı: yazılacak bir yanıt yok, bu bir sunucu hatası da değil.
            // Genel yakalayıcıya düşerse her kopan bağlantı "İşlenmemiş hata" alarmı üretirdi.
            logger.LogDebug("İstemci isteği iptal etti: {Path}", context.Request.Path);
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            logger.LogError(ex, "İşlenmemiş hata: {Path}", context.Request.Path);
            var message = environment.IsProduction()
                ? "Beklenmeyen bir hata oluştu."
                : $"{ex.GetType().Name}: {ex.Message}";
            await ApiErrorResponse.WriteAsync(context, 500, "internal_error", message);
        }
    }
}
