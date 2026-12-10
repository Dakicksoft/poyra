using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Poyra.Connectors.NestPay;
using Poyra.Modules.Connectors;
using Poyra.Modules.Connectors.Domain;
using Poyra.Modules.Customers;
using Poyra.Modules.Customers.Domain;
using Poyra.Modules.PaymentLinks;
using Poyra.Modules.PaymentLinks.Domain;
using Poyra.Modules.Payments;
using Poyra.Modules.Payments.Domain;
using Poyra.Modules.Tenancy;
using Poyra.Modules.Routing;
using Poyra.Modules.Routing.Domain;
using Poyra.Modules.Tenancy.Features.CreateTenant;
using Poyra.Modules.Webhooks;
using Poyra.Modules.Webhooks.Domain;
using Poyra.Persistence;
using Poyra.SharedKernel.Cqrs;
using Poyra.SharedKernel.Domain;
using Poyra.SharedKernel.Time;

namespace Poyra.Api.Database;

/// <summary>
/// Demo satırlarını yazar. Hiçbir metodu veri SİLMEZ; tohumlayıcı zaten yalnız
/// işyeri bulunmayan bir veritabanında çağırır.
/// </summary>
public static class DemoDataWriter
{
    /// <summary>
    /// tenants RLS'siz bir platform tablosudur; işyeri bağlamı kurulmadan sorgulanır
    /// (CreateTenantHandler da slug çakışmasını aynı şekilde kontrol ediyor).
    /// </summary>
    public static async Task<bool> TenantExistsAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<TenancyDbContext>();
        return await db.Tenants.AnyAsync(cancellationToken);
    }

    public static async Task WriteAsync(
        IServiceProvider services,
        DemoSeedOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var dispatcher = services.GetRequiredService<IDispatcher>();

        // Mevcut ve doğrulanmış yol: organizasyon + işyeri + varsayılan profil +
        // API anahtarı + parolası hash'lenmiş sahip kullanıcı birlikte kurulur.
        // Elle User üretip parola hash'lemek bu yolu atlamak olurdu.
        var tenant = await dispatcher.Send(
            new CreateTenantCommand(
                options.TenantName,
                options.TenantSlug,
                options.Email,
                options.Password,
                options.OwnerName),
            cancellationToken);

        logger.LogInformation(
            "Demo işyeri kuruldu: {Slug} ({TenantId}).", tenant.Slug, tenant.TenantId);

        // CreateTenantHandler işyeri bağlamını kendisi kurdu; buradan sonraki modül
        // yazmaları RLS altında o işyerine düşer.
        var accountId = await WriteConnectorAndRulesAsync(services, tenant.TenantId, cancellationToken);

        await WriteCustomersAndPaymentsAsync(
            services, tenant.TenantId, tenant.ProfileId, accountId, cancellationToken);

        logger.LogInformation("Demo müşteri, ödeme ve bağlantı verisi yazıldı.");
    }

    /// <summary>Rota kuralının yönlendirdiği POS etiketi — ikisi aynı olmak zorunda.</summary>
    private const string DemoConnectorLabel = "Demo POS (test)";

    /// <summary>
    /// POS bağlantısı, rota kuralı, ödeme linki ve webhook ucu — panelin ilgili
    /// ekranları boş açılmasın diye. Bağlantıda GERÇEK banka kimliği yoktur:
    /// kimlik alanı boş, TestMode açık.
    /// </summary>
    private static async Task<Guid> WriteConnectorAndRulesAsync(
        IServiceProvider services, Guid tenantId, CancellationToken cancellationToken)
    {
        var connectorsDb = services.GetRequiredService<ConnectorsDbContext>();
        var account = new ConnectorAccount
        {
            TenantId = tenantId,
            ConnectorKey = NestPayConnector.ConnectorKey,
            Label = DemoConnectorLabel,
            CredentialsEncrypted = [],   // demo: gerçek kimlik yok
            TestMode = true,
            Priority = 100,
        };
        connectorsDb.ConnectorAccounts.Add(account);
        await connectorsDb.SaveChangesAsync(cancellationToken);

        // Belge RuleDocument şemasıdır (src/Modules/Poyra.Modules.Routing/Dsl/RuleDocument.cs).
        // Hesaplar etiketle referanslanır, o yüzden DemoConnectorLabel ile birebir aynı.
        var routingDb = services.GetRequiredService<RoutingDbContext>();
        routingDb.RoutingRules.Add(new RoutingRule
        {
            TenantId = tenantId,
            Name = "Demo rota",
            IsActive = true,
            Document = $$"""
                {
                  "rules": [
                    {
                      "name": "Yüksek tutar",
                      "when": { "all": [ { "fact": "amount_minor", "op": "gte", "value": 100000 } ] },
                      "route": ["{{DemoConnectorLabel}}"],
                      "reason": "yüksek tutar → {{DemoConnectorLabel}}"
                    }
                  ],
                  "strategy": "priority",
                  "fallback": ["{{DemoConnectorLabel}}"],
                  "guards": { "skipUnhealthy": true, "maxAttempts": 2 }
                }
                """,
        });
        await routingDb.SaveChangesAsync(cancellationToken);

        // Link, ödeme sayfasının slug ile bulabilmesi için arama kaydıyla BİRLİKTE yazılır
        // (CreatePaymentLink akışıyla aynı). Arama kaydı yoksa müşteri 404 görür.
        var linksDb = services.GetRequiredService<PaymentLinksDbContext>();
        var link = new PaymentLink
        {
            TenantId = tenantId,
            Slug = PaymentLink.NewSlug(),
            Description = "Kablosuz kulaklık",
            AmountMinor = 249900,
            MaxInstallments = 6,
            MaxUsage = 0,   // sınırsız
        };
        linksDb.PaymentLinks.Add(link);
        linksDb.PaymentLinkLookups.Add(new PaymentLinkLookup
        {
            Slug = link.Slug,
            TenantId = link.TenantId,
            PaymentLinkId = link.Id,
        });
        await linksDb.SaveChangesAsync(cancellationToken);

        var webhooksDb = services.GetRequiredService<WebhooksDbContext>();
        webhooksDb.WebhookEndpoints.Add(new WebhookEndpoint
        {
            TenantId = tenantId,
            Url = "https://ornek.test/poyra/webhook",
            EventTypes = ["payment.succeeded", "payment.failed"],
            SecretEncrypted = [],
            Active = true,
        });
        await webhooksDb.SaveChangesAsync(cancellationToken);

        return account.Id;
    }

    /// <summary>
    /// Demo müşterileri ve son 30 güne yayılmış ödemeler. Her ödemenin bir POS
    /// denemesi vardır: panelin hacim, onay oranı ve POS kolonları denemeden okunur;
    /// denemesiz ödeme Genel Bakış'ı sıfır gösterir. Tutarlar ve tarihler SABİTTİR
    /// (Random yok): demo ekran görüntüleri dağıtımlar arasında değişmesin.
    /// </summary>
    private static async Task WriteCustomersAndPaymentsAsync(
        IServiceProvider services, Guid tenantId, Guid profileId, Guid accountId,
        CancellationToken cancellationToken)
    {
        var customersDb = services.GetRequiredService<CustomersDbContext>();
        var paymentsDb = services.GetRequiredService<PaymentsDbContext>();
        var now = services.GetRequiredService<IClock>().UtcNow;

        string[,] people =
        {
            { "mus-001", "Ayşe Yılmaz",   "ayse@ornek.test",   "+905321112233" },
            { "mus-002", "Mehmet Demir",  "mehmet@ornek.test", "+905332223344" },
            { "mus-003", "Zeynep Kaya",   "zeynep@ornek.test", "+905343334455" },
            { "mus-004", "Emre Şahin",    "emre@ornek.test",   "+905354445566" },
            { "mus-005", "Elif Çelik",    "elif@ornek.test",   "+905365556677" },
            { "mus-006", "Burak Aydın",   "burak@ornek.test",  "+905376667788" },
            { "mus-007", "Selin Arslan",  "selin@ornek.test",  "+905387778899" },
        };

        for (var i = 0; i < people.GetLength(0); i++)
        {
            customersDb.Customers.Add(new Customer
            {
                TenantId = tenantId,
                Ref = people[i, 0],
                Name = people[i, 1],
                Email = people[i, 2],
                Phone = people[i, 3],
            });
        }

        await customersDb.SaveChangesAsync(cancellationToken);

        // Kart bilgileri: BIN + maske, banka EFT kodu, program, şema. Gerçek kart numarası DEĞİL.
        (string Pan, string Bank, string Program, string Brand)[] cards =
        [
            ("540667******1043", "0062", "Bonus", "mastercard"),
            ("454360******8127", "0064", "Maximum", "visa"),
            ("492130******3355", "0067", "World", "visa"),
            ("979203******6021", "0010", "Bankkart", "troy"),
            ("552608******7419", "0046", "Axess", "mastercard"),
            ("415565******2290", "0111", "CardFinans", "visa"),
        ];

        (string Code, string Raw, string Message)[] declines =
        [
            ("poyra.insufficient_funds", "51", "Yetersiz bakiye"),
            ("poyra.three_ds_failed", "MD:0", "3D doğrulama başarısız"),
            ("poyra.card_declined", "05", "Onaylanmadı"),
            ("poyra.expired_card", "54", "Kartın süresi dolmuş"),
        ];

        // ~3 ödeme/gün, 30 gün. Her yedinci deneme reddedilir (~%86 onay oranı).
        const int count = 92;
        var intents = new List<PaymentIntent>(count);
        var attempts = new List<PaymentAttempt>(count);

        // Sabit tohumlu doğrusal eşlenik üreteç: tutarlar düzensiz görünür ama her
        // kurulumda aynıdır (Random'ın sürümler arası çıktısına bağlı kalınmaz).
        var seed = 20261210L;
        long Next() => seed = (seed * 1103515245 + 12345) & 0x7fffffff;

        for (var i = 0; i < count; i++)
        {
            // 89,90 ₺ ile ~3.900 ₺ arası; küçük sepetler daha sık.
            var r = Next() % 1000;
            var amount = 8990 + (r * r * 381 / 1000);
            var installments = (i % 5) switch { 0 => 3, 3 => 6, _ => 1 };
            var payment = PaymentIntent.Create(
                tenantId,
                profileId,
                Money.Of(amount, "TRY"),
                $"Sipariş #{48210 + i}",
                installments: installments,
                customerRef: people[i % people.GetLength(0), 0],
                channel: i % 6 == 0 ? "link" : "api");

            var attempt = PaymentAttempt.Open(payment, 1, NestPayConnector.ConnectorKey, accountId);
            var card = cards[i % cards.Length];
            attempt.AttachCardFacts(card.Program, card.Bank, card.Brand);
            attempt.LatencyMs = 640 + ((i * 137) % 1400);

            var declined = i % 7 == 3;
            var decline = declines[i % declines.Length];
            attempt.MarkDirectAuthorized(
                success: !declined,
                authCode: declined ? null : $"{(i * 48271) % 1000000:D6}",
                connectorTxnId: $"DEMO{i:D6}",
                maskedPan: card.Pan,
                unifiedCode: declined ? decline.Code : "",
                rawCode: declined ? decline.Raw : null,
                rawMessage: declined ? decline.Message : null,
                now: now);

            if (declined)
                payment.MarkFailed();
            else
                payment.MarkSucceededDirect();

            paymentsDb.PaymentIntents.Add(payment);
            paymentsDb.PaymentAttempts.Add(attempt);
            intents.Add(payment);
            attempts.Add(attempt);
        }

        await paymentsDb.SaveChangesAsync(cancellationToken);

        // Tarihleri geriye yay: en eski 29 gün önce, son birkaçı bugün. Saatler iş
        // saatlerine dağılır. Denetim yorumlayıcısı CreatedAt'i YALNIZ Added durumunda
        // yazar; bu ikinci kayıt Modified olduğu için üzerine yazmaz.
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        for (var i = 0; i < intents.Count; i++)
        {
            var daysAgo = 29 - (i * 30 / count);
            var minutes = 6 * 60 + ((i * 211) % (11 * 60));   // 09:00–20:00 (TSİ)
            var at = today.AddDays(-daysAgo).AddMinutes(minutes);
            if (at > now)
                at = now.AddMinutes(-(count - i) * 7);

            intents[i].CreatedAt = at;
            attempts[i].CreatedAt = at;
        }

        await paymentsDb.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Verilen işi oturum düzeyi advisory lock altında koşturur.
    ///
    /// Her modülün kendi DbContext'i (dolayısıyla kendi bağlantısı) var; tek transaction
    /// hepsini kapsayamaz. Bu yüzden kilit, tohumlama boyunca AÇIK TUTULAN ayrı bir
    /// bağlantıda alınır. Böylece iki API kopyası aynı anda kalksa bile "işyeri var mı?"
    /// kontrolü ile yazma arasına başka kimse giremez.
    /// </summary>
    public static async Task RunLockedAsync(
        string connectionString, Func<Task> work, CancellationToken cancellationToken)
    {
        await using var lockConnection = new NpgsqlConnection(connectionString);
        await lockConnection.OpenAsync(cancellationToken);

        await using (var acquire = new NpgsqlCommand(LockSql, lockConnection))
            await acquire.ExecuteNonQueryAsync(cancellationToken);

        try
        {
            await work();
        }
        finally
        {
            // Bağlantı kapanınca oturum kilitleri zaten düşer; bu açık bırakma
            // yalnız niyeti okunur kılıyor.
            await using var release = new NpgsqlCommand(UnlockSql, lockConnection);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private const string LockSql = "SELECT pg_advisory_lock(20260826)";
    private const string UnlockSql = "SELECT pg_advisory_unlock(20260826)";
}
