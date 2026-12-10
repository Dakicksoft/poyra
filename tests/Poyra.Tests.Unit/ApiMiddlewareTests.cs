using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Poyra.Api.Middleware;
using Poyra.SharedKernel.Audit;
using Poyra.SharedKernel.Errors;
using Poyra.SharedKernel.Tenancy;
using Shouldly;
using Xunit;

namespace Poyra.Tests.Unit;

/// <summary>
/// Poyra.Api middleware'lerinin uç durumları: kopan istemci bağlantısı, Kestrel'in
/// "yanıt başladıktan sonra durum kodu değişmez" kuralı ve platform anahtarı reddi.
/// </summary>
public sealed class ApiMiddlewareTests
{
    [Fact]
    public async Task Audit_is_recorded_even_when_client_aborts_after_success()
    {
        // İşlem başarılı bitti, sonra istemci bağlantıyı kapattı: iz yine de yazılmalı.
        var trail = new CapturingAuditTrail();
        var context = NewContext("POST", "/v1/refunds", services => services.AddSingleton<IAuditTrail>(trail));
        using var aborted = new CancellationTokenSource();
        context.RequestAborted = aborted.Token;

        var tenant = new TenantContext();
        tenant.Set(Guid.NewGuid());

        var middleware = new AuditMiddleware(_ =>
        {
            aborted.Cancel();
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, tenant, new UserContext());

        trail.Recorded.ShouldNotBeNull();
        trail.Recorded.Action.ShouldBe("refund.created");
        trail.Token.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task Client_abort_is_not_reported_as_server_error()
    {
        var logger = new CapturingLogger<ExceptionHandlingMiddleware>();
        var context = NewContext("GET", "/v1/payments");
        using var aborted = new CancellationTokenSource();
        aborted.Cancel();
        context.RequestAborted = aborted.Token;

        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationCanceledException(aborted.Token), logger, new FakeEnvironment());

        await middleware.InvokeAsync(context);

        logger.ErrorCount.ShouldBe(0);
        context.Response.StatusCode.ShouldBe(200);
    }

    [Fact]
    public async Task Cancellation_without_client_abort_is_still_an_internal_error()
    {
        // Örn. bir dış HTTP çağrısının zaman aşımı: istemci hâlâ bağlı, bu gerçek bir hata.
        var logger = new CapturingLogger<ExceptionHandlingMiddleware>();
        var context = NewContext("GET", "/v1/payments");

        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new TaskCanceledException(), logger, new FakeEnvironment());

        await middleware.InvokeAsync(context);

        logger.ErrorCount.ShouldBe(1);
        context.Response.StatusCode.ShouldBe(500);
        (await ReadBody(context)).GetProperty("code").GetString().ShouldBe("internal_error");
    }

    [Fact]
    public async Task Error_response_sets_status_before_body_under_kestrel_rules()
    {
        // Kestrel gibi davranan yanıt: gövde yazılınca başlar, sonra durum kodu atamak patlar.
        var context = NewContext("POST", "/v1/payments");
        var response = new KestrelLikeResponseFeature();
        context.Features.Set<IHttpResponseFeature>(response);
        context.Features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(response.Body));

        var middleware = new ExceptionHandlingMiddleware(
            _ => throw PoyraException.Conflict("payments.conflict", "Çakışma."),
            new CapturingLogger<ExceptionHandlingMiddleware>(), new FakeEnvironment());

        await middleware.InvokeAsync(context);
        await context.Response.Body.FlushAsync();

        response.StatusCode.ShouldBe(409);
        response.HasStarted.ShouldBeTrue();

        // Gövde şekli sözleşmedir: yalnız code, message, errors — bu adlarla.
        response.Buffer.Position = 0;
        using var json = await JsonDocument.ParseAsync(response.Buffer);
        json.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(["code", "message", "errors"]);
        json.RootElement.GetProperty("code").GetString().ShouldBe("payments.conflict");
        json.RootElement.GetProperty("errors").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData("test-admin-key-but-longer")]
    public async Task Platform_endpoint_rejects_wrong_platform_key(string provided)
    {
        var context = NewContext("POST", "/v1/tenants");
        context.Request.Headers[TenantResolutionMiddleware.PlatformKeyHeader] = provided;
        var nextCalled = false;

        var middleware = new TenantResolutionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await InvokePlatformBranch(middleware, context);

        nextCalled.ShouldBeFalse();
        context.Response.StatusCode.ShouldBe(401);
        (await ReadBody(context)).GetProperty("code").GetString().ShouldBe("platform_key_required");
    }

    [Fact]
    public async Task Platform_endpoint_accepts_correct_platform_key()
    {
        var context = NewContext("POST", "/v1/tenants");
        context.Request.Headers[TenantResolutionMiddleware.PlatformKeyHeader] = AdminKey;
        var nextCalled = false;

        var middleware = new TenantResolutionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await InvokePlatformBranch(middleware, context);

        nextCalled.ShouldBeTrue();
    }

    private const string AdminKey = "test-admin-key";

    // Platform dalı veritabanına ve JWT'ye dokunmadan döner; o bağımlılıklar burada kullanılmaz.
    private static Task InvokePlatformBranch(TenantResolutionMiddleware middleware, HttpContext context)
        => middleware.InvokeAsync(
            context,
            new TenantContext(),
            new UserContext(),
            tenancy: null!,
            jwt: null!,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Platform:AdminKey"] = AdminKey })
                .Build(),
            new FakeEnvironment());

    private static DefaultHttpContext NewContext(
        string method, string path, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configure?.Invoke(services);

        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<JsonElement> ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        return json.RootElement.Clone();
    }

    private sealed class CapturingAuditTrail : IAuditTrail
    {
        public AuditEvent? Recorded { get; private set; }
        public CancellationToken Token { get; private set; }

        public Task RecordAsync(AuditEvent entry, CancellationToken ct)
        {
            // Gerçek yazıcı gibi: iptal edilmiş token ile kayıt yazılamaz.
            ct.ThrowIfCancellationRequested();
            Recorded = entry;
            Token = ct;
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public int ErrorCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                ErrorCount++;
        }
    }

    private sealed class FakeEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Poyra.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    /// <summary>
    /// Kestrel'in yanıt kuralını taklit eder: gövdeye ilk yazmada yanıt başlar ve
    /// ardından durum kodu atamak <see cref="InvalidOperationException"/> fırlatır.
    /// </summary>
    private sealed class KestrelLikeResponseFeature : IHttpResponseFeature
    {
        private int _statusCode = 200;

        public KestrelLikeResponseFeature() => Body = new StartOnWriteStream(this);

        public MemoryStream Buffer => (MemoryStream)Body;

        public int StatusCode
        {
            get => _statusCode;
            set
            {
                if (HasStarted)
                    throw new InvalidOperationException("Yanıt başladı; durum kodu değiştirilemez.");
                _statusCode = value;
            }
        }

        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; }
        public bool HasStarted { get; set; }

        public void OnStarting(Func<object, Task> callback, object state) { }

        public void OnCompleted(Func<object, Task> callback, object state) { }

        private sealed class StartOnWriteStream(KestrelLikeResponseFeature owner) : MemoryStream
        {
            public override void Write(byte[] buffer, int offset, int count)
            {
                owner.HasStarted = true;
                base.Write(buffer, offset, count);
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                owner.HasStarted = true;
                return base.WriteAsync(buffer, cancellationToken);
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                owner.HasStarted = true;
                return base.WriteAsync(buffer, offset, count, cancellationToken);
            }
        }
    }
}
