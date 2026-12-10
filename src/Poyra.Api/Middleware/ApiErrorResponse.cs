namespace Poyra.Api.Middleware;

/// <summary>
/// API'nin tek hata gövdesi: <c>{ "code", "message", "errors" }</c>. Middleware'ler
/// aynı şekli tek yerden yazar; alan adları web JSON varsayılanıyla (camelCase) çıkar.
/// </summary>
internal sealed record ApiError(string Code, string Message, object? Errors);

internal static class ApiErrorResponse
{
    /// <summary>
    /// Durum kodunu ÖNCE atar, gövdeyi sonra yazar: gövde yazıldığı an yanıt başlar ve
    /// Kestrel artık durum kodu değiştirilmesine izin vermez.
    /// </summary>
    public static Task WriteAsync(
        HttpContext context, int statusCode, string code, string message, object? errors = null)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new ApiError(code, message, errors));
    }
}
