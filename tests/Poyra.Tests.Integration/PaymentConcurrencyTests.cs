using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Poyra.Api;
using Shouldly;
using Xunit;

namespace Poyra.Tests.Integration;

/// <summary>
/// Para hareketlerinde eşzamanlılık: aynı 3DS dönüşünün iki kez işlenmemesi ve eşzamanlı
/// iadelerin çekilen tutarı aşmaması. Gerçek HTTP + gerçek RLS'li Postgres üzerinde,
/// istekler AYNI ANDA gönderilerek koşar.
/// </summary>
[Collection("postgres")]
public sealed class PaymentConcurrencyTests : IDisposable
{
    private const string AdminKey = "test-admin-key";
    private const int ParallelRequests = 8;

    private readonly PostgresFixture _fixture;
    private readonly WebApplicationFactory<ApiEntryPoint> _factory;
    private readonly HttpClient _client;

    public PaymentConcurrencyTests(PostgresFixture fixture)
    {
        _fixture = fixture;
        _factory = new WebApplicationFactory<ApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Poyra", fixture.AppCs);
            builder.UseSetting("ConnectionStrings:PoyraMigrations", fixture.OwnerCs);
            builder.UseSetting("Database:AutoMigrate", "false");
            builder.UseSetting("Platform:AdminKey", AdminKey);
            builder.UseSetting("Poyra:PublicBaseUrl", "http://localhost");
            builder.UseSetting("Poyra:CredentialKey", Convert.ToBase64String(new byte[32]));
        });
        _client = _factory.CreateClient();
    }

    public void Dispose() => _factory.Dispose();

    private sealed record TenantCreated(Guid TenantId, string Slug, string ApiKey);
    private sealed record NextAction(string Type, string Url, string Method, Dictionary<string, string> Fields);
    private sealed record PaymentDto(string Id, string Status, long AmountMinor, NextAction? NextAction);
    private sealed record CallbackResp(string PaymentId, string Status);

    [Fact]
    public async Task Concurrent_bank_callbacks_complete_payment_exactly_once()
    {
        var apiKey = await CreateTenantWithMockAccountAsync();
        var payment = await CreateAndConfirmAsync(apiKey, 50_000);
        var action = payment.NextAction!;

        // Banka bildirimi ve tarayıcı yönlendirmesi aynı anda: aynı form, aynı belirteç.
        var responses = await Task.WhenAll(Enumerable.Range(0, ParallelRequests).Select(_ =>
            _client.PostAsync(action.Url, new FormUrlEncodedContent(action.Fields))));

        foreach (var response in responses)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            (await response.Content.ReadFromJsonAsync<CallbackResp>())!.Status.ShouldBe("succeeded");
        }

        (await CountEventsAsync(payment.Id, "payment.succeeded")).ShouldBe(1);
        (await CountOutboxAsync(payment.Id, "payment.succeeded")).ShouldBe(1);
    }

    [Fact]
    public async Task Concurrent_partial_refunds_never_exceed_charged_amount()
    {
        var apiKey = await CreateTenantWithMockAccountAsync();
        var payment = await CreateAndConfirmAsync(apiKey, 100_000);
        await _client.PostAsync(payment.NextAction!.Url, new FormUrlEncodedContent(payment.NextAction.Fields));

        // 100.000'lik çekime aynı anda 60.000'lik iadeler: yalnız BİRİ sığar.
        var responses = await Task.WhenAll(Enumerable.Range(0, ParallelRequests).Select(_ =>
            Send(HttpMethod.Post, "/v1/refunds", new { paymentId = payment.Id, amountMinor = 60_000 }, apiKey)));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        foreach (var rejected in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await rejected.Content.ReadAsStringAsync()).ShouldContain("refund.amount_exceeds_remaining");
        }

        (await SumActiveRefundsAsync(payment.Id)).ShouldBe(60_000);
    }

    private async Task<string> CreateTenantWithMockAccountAsync()
    {
        var tenantResponse = await Send(HttpMethod.Post, "/v1/tenants",
            new { name = "Eşzamanlılık Testi", slug = "es-" + Guid.NewGuid().ToString("N")[..10] },
            platformKey: AdminKey);
        var tenant = (await tenantResponse.Content.ReadFromJsonAsync<TenantCreated>())!;

        var account = await Send(HttpMethod.Post, "/v1/connector-accounts",
            new
            {
                connectorKey = "mockbank",
                label = "Mock POS",
                credentials = new Dictionary<string, string> { ["secret"] = "s3cret" },
                priority = 1,
            },
            tenant.ApiKey);
        account.StatusCode.ShouldBe(HttpStatusCode.OK, await account.Content.ReadAsStringAsync());

        return tenant.ApiKey;
    }

    private async Task<PaymentDto> CreateAndConfirmAsync(string apiKey, long amountMinor)
    {
        var response = await Send(HttpMethod.Post, "/v1/payments",
            new { amountMinor, currency = "TRY", confirm = true }, apiKey);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PaymentDto>())!;
    }

    private Task<HttpResponseMessage> Send(
        HttpMethod method, string path, object body, string? apiKey = null, string? platformKey = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        if (apiKey is not null)
            request.Headers.Add("X-Api-Key", apiKey);
        if (platformKey is not null)
            request.Headers.Add("X-Platform-Key", platformKey);
        return _client.SendAsync(request);
    }

    // Doğrulama sorguları sahip rolüyle koşar: RLS'siz, tüm satırları görür.
    private Task<long> CountEventsAsync(string paymentPublicId, string eventType)
        => ScalarAsync(
            """
            SELECT count(*) FROM payment_events e
            JOIN payment_intents p ON p.id = e.payment_intent_id
            WHERE p.public_id = @payment AND e.event_type = @type
            """,
            ("payment", paymentPublicId), ("type", eventType));

    private Task<long> CountOutboxAsync(string paymentPublicId, string eventType)
        => ScalarAsync(
            "SELECT count(*) FROM outbox_messages WHERE event_type = @type AND payload->>'payment_id' = @payment",
            ("payment", paymentPublicId), ("type", eventType));

    private Task<long> SumActiveRefundsAsync(string paymentPublicId)
        => ScalarAsync(
            """
            SELECT coalesce(sum(r.amount_minor), 0) FROM refunds r
            JOIN payment_intents p ON p.id = r.payment_intent_id
            WHERE p.public_id = @payment AND r.status <> 'failed'
            """,
            ("payment", paymentPublicId));

    private async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerCs);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
