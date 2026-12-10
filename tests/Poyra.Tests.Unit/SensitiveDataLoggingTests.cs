using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Poyra.Api.Infrastructure;
using Poyra.Modules.Payments.Features.ConfirmDirect;
using Poyra.Modules.Tenancy.Infrastructure;
using Poyra.Modules.Vault.Features;
using Poyra.SharedKernel.Messaging;
using Shouldly;
using Xunit;

namespace Poyra.Tests.Unit;

/// <summary>
/// Hassas verinin günlüğe ya da kalıcı özete düşmemesi: şifre sıfırlama bağlantıları,
/// SMS gövdeleri, kart numarası ve CVV.
/// </summary>
public sealed class SensitiveDataLoggingTests
{
    private const string Pan = "4508034508034509";
    private const string Cvv = "000";
    private const string ResetLink = "https://panel.ornek.com/reset?token=gizli-tek-kullanimlik";

    private static readonly EmailMessage ResetMail = new(
        null, "ayse@ornek.com", "Şifre sıfırlama", $"<a href=\"{ResetLink}\">", ResetLink, "password_reset");

    private static readonly SmsMessage OtpSms = new(null, "+905321234567", "Doğrulama kodunuz: 482913", "otp");

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public async Task Email_fallback_does_not_log_body_outside_development(string environment)
    {
        var logger = new CapturingLogger<LoggingEmailTransport>();

        await new LoggingEmailTransport(logger, new FakeEnvironment(environment))
            .SendAsync(ResetMail, CancellationToken.None);

        var line = logger.Messages.ShouldHaveSingleItem();
        line.ShouldNotContain("token=");
        line.ShouldNotContain("ayse@ornek.com");
        line.ShouldContain("password_reset");
        line.ShouldContain("a***@ornek.com");
    }

    [Fact]
    public async Task Email_fallback_logs_body_in_development()
    {
        // Geliştiricinin yerelde bağlantıya tıklayabilmesi bu yedeğin asıl amacı.
        var logger = new CapturingLogger<LoggingEmailTransport>();

        await new LoggingEmailTransport(logger, new FakeEnvironment(Environments.Development))
            .SendAsync(ResetMail, CancellationToken.None);

        logger.Messages.ShouldHaveSingleItem().ShouldContain(ResetLink);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Sms_fallback_does_not_log_body_outside_development(string environment)
    {
        var logger = new CapturingLogger<LoggingSmsTransport>();

        await new LoggingSmsTransport(logger, new FakeEnvironment(environment))
            .SendAsync(OtpSms, CancellationToken.None);

        var line = logger.Messages.ShouldHaveSingleItem();
        line.ShouldNotContain("482913");
        line.ShouldNotContain("+905321234567");
        line.ShouldContain("***4567");
    }

    [Fact]
    public async Task Sms_fallback_logs_body_in_development()
    {
        var logger = new CapturingLogger<LoggingSmsTransport>();

        await new LoggingSmsTransport(logger, new FakeEnvironment(Environments.Development))
            .SendAsync(OtpSms, CancellationToken.None);

        logger.Messages.ShouldHaveSingleItem().ShouldContain("482913");
    }

    [Fact]
    public void Idempotency_hash_is_keyed_and_stable()
    {
        const string endpoint = "POST /v1/payments/pay_1/confirm-direct";
        var body = $$"""{"card_number":"{{Pan}}","cvv":"{{Cvv}}"}""";

        var hasher = Hasher(Enumerable.Repeat((byte)5, 32));
        var hash = hasher.Hash(endpoint, body);

        hash.Length.ShouldBe(64); // sütun HasMaxLength(64)
        hash.ShouldBe(hasher.Hash(endpoint, body));
        hash.ShouldNotBe(hasher.Hash(endpoint, body.Replace(Cvv, "001")));

        // Anahtarsız özetle aynı olmamalı: veritabanını gören biri onu kaba kuvvetle çözebilirdi.
        var unkeyed = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{endpoint}\n{body}")));
        hash.ShouldNotBe(unkeyed);

        // Anahtar değişirse özet de değişir: özet sunucu sırrına bağlıdır.
        hash.ShouldNotBe(Hasher(Enumerable.Repeat((byte)9, 32)).Hash(endpoint, body));
    }

    [Fact]
    public void Card_bearing_records_do_not_print_card_number_or_cvv()
    {
        object[] records =
        [
            new ConfirmDirectRequest(Pan, 12, 2030, Cvv, "Ayşe Yılmaz"),
            new ConfirmDirectPaymentCommand("pay_1", Pan, 12, 2030, Cvv, "Ayşe Yılmaz", null, null, null),
            new TokenizeCardRequest(Pan, 12, 2030, "Ayşe Yılmaz"),
            new TokenizeCardCommand(Pan, 12, 2030, "Ayşe Yılmaz", null),
        ];

        foreach (var record in records)
        {
            var text = record.ToString()!;
            text.ShouldNotContain(Pan);
            text.ShouldNotContain($"Cvv = {Cvv}");
            text.ShouldNotContain("Ayşe");
            text.ShouldContain("450803******4509");
        }
    }

    private static IdempotencyRequestHasher Hasher(IEnumerable<byte> key)
        => new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Poyra:VaultKey"] = Convert.ToBase64String(key.ToArray()),
            })
            .Build());

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Poyra.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
