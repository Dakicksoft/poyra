using System.Globalization;
using Poyra.Modules.Payments.Domain;
using Poyra.Modules.Routing.Contracts;

namespace Poyra.Panel.Components;


public static class Fmt
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string Money(long amountMinor, string currency)
    {
        var symbol = currency switch { "TRY" => "₺", "USD" => "$", "EUR" => "€", _ => currency };
        return $"{(amountMinor / 100m).ToString("N2", Tr)} {symbol}";
    }

    public static string Date(DateTimeOffset value)
        => value.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", Tr);

    public static string DateOnly(DateOnly value) => value.ToString("dd.MM.yyyy", Tr);

    /// <summary>Listelerde okunur tarih: "Bugün 14:32", "Dün 09:10", "8 Ara 14:20".
    /// Tam tarih title'da durur (Date ile).</summary>
    public static string When(DateTimeOffset value, DateTimeOffset? now = null)
    {
        var local = value.ToOffset(TimeSpan.FromHours(3));
        var today = (now ?? DateTimeOffset.UtcNow).ToOffset(TimeSpan.FromHours(3)).Date;
        var time = local.ToString("HH:mm", Tr);
        if (local.Date == today) return $"Bugün {time}";
        if (local.Date == today.AddDays(-1)) return $"Dün {time}";
        return local.Year == today.Year
            ? local.ToString("d MMM HH:mm", Tr)
            : local.ToString("d MMM yyyy", Tr);
    }

    /// <summary>Kartın son dört hanesi: "•••• 1043". Maske yoksa boş.</summary>
    public static string CardLast4(string? maskedPan)
        => maskedPan is { Length: >= 4 } ? $"•••• {maskedPan[^4..]}" : "";

    /// <summary>Konnektör anahtarının okunur adı (listelerde "nestpay" yerine "NestPay").</summary>
    public static string ConnectorName(string? key) => key switch
    {
        null or "" => "—",
        "adyen" => "Adyen",
        "ahlpay" => "AHL Pay",
        "ccpayment" => "CCPayment",
        "craftgate" => "Craftgate",
        "gvp" => "Garanti VPOS",
        "intervpos" => "InterVPOS",
        "iyzico" => "iyzico",
        "kuveytturk" => "Kuveyt Türk",
        "lidio" => "Lidio",
        "moka" => "Moka",
        "nestpay" => "NestPay",
        "parampos" => "ParamPOS",
        "payflex" => "Payflex",
        "payfor" => "PayFor",
        "paynkolay" => "Pay N Kolay",
        "payten" => "Payten",
        "paytr" => "PayTR",
        "posnet" => "POSNET",
        "stripe" => "Stripe",
        "tami" => "Tami",
        "vakifkatilim" => "Vakıf Katılım",
        _ => key,
    };

    /// <summary>Rolün Türkçe adı (veritabanı değeri İngilizce kalır).</summary>
    public static string RoleName(string role) => role switch
    {
        "owner" => "Sahip",
        "admin" => "Yönetici",
        "finance" => "Finans",
        "operations" => "Operasyon",
        "developer" => "Geliştirici",
        "auditor" => "Denetçi",
        _ => role,
    };

    /// <summary>Ad ya da e-postadan iki harflik baş harf (avatar için).</summary>
    public static string Initials(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "?";
        var name = text.Split('@')[0];
        var parts = name.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var letters = parts.Length >= 2 ? $"{parts[0][0]}{parts[1][0]}" : name[..Math.Min(2, name.Length)];
        return letters.ToUpper(Tr);
    }

    public static string ShortId(string? id, int length = 14)
        => id is null ? "—" : id.Length <= length ? id : id[..length] + "…";

    public static string Percent(double ratio) => string.Create(Tr, $"%{ratio * 100:0.0}");

    public static string RateBps(int bps) => string.Create(Tr, $"%{bps / 100m:0.00}");

    public static string PaymentStatus(PaymentStatus status) => status switch
    {
        Poyra.Modules.Payments.Domain.PaymentStatus.Created => "Oluşturuldu",
        Poyra.Modules.Payments.Domain.PaymentStatus.RequiresAction => "3D bekleniyor",
        Poyra.Modules.Payments.Domain.PaymentStatus.Processing => "İşleniyor",
        Poyra.Modules.Payments.Domain.PaymentStatus.Succeeded => "Başarılı",
        Poyra.Modules.Payments.Domain.PaymentStatus.Failed => "Başarısız",
        Poyra.Modules.Payments.Domain.PaymentStatus.Cancelled => "İptal edildi",
        Poyra.Modules.Payments.Domain.PaymentStatus.Expired => "Süresi doldu",
        _ => status.ToString(),
    };

    /// <summary>
    /// Ödemenin Poyra'ya girdiği kanal. Boş dönerse satır hiç basılmaz: kanal alanı
    /// eklenmeden önceki ödemelerde bu bilgi YOKTUR ve uydurulmaz.
    /// </summary>
    public static string Channel(string? channel) => channel switch
    {
        PaymentChannels.Api => "API",
        PaymentChannels.Link => "Ödeme linki",
        PaymentChannels.Field => "Saha tahsilatı",
        PaymentChannels.Subscription => "Abonelik yenilemesi",
        _ => "",
    };

    public static string StatusClass(PaymentStatus status) => status switch
    {
        Poyra.Modules.Payments.Domain.PaymentStatus.Succeeded => "ok",
        Poyra.Modules.Payments.Domain.PaymentStatus.Failed => "err",
        Poyra.Modules.Payments.Domain.PaymentStatus.RequiresAction => "wait",
        Poyra.Modules.Payments.Domain.PaymentStatus.Cancelled => "muted",
        _ => "info",
    };

    public static string Error(string? unifiedCode) => unifiedCode switch
    {
        null or "" => "",
        "poyra.card_declined" => "Kart reddedildi",
        "poyra.insufficient_funds" => "Yetersiz bakiye veya limit",
        "poyra.expired_card" => "Kartın süresi dolmuş",
        "poyra.invalid_card" => "Geçersiz kart",
        "poyra.invalid_amount" => "Geçersiz tutar",
        "poyra.transaction_not_permitted" => "Kart bu işleme kapalı",
        "poyra.limit_exceeded" => "Limit aşıldı",
        "poyra.three_ds_failed" => "3D doğrulama başarısız",
        "poyra.three_ds_timeout" => "3D doğrulama süresi doldu",
        "poyra.callback_signature_invalid" => "Banka dönüş imzası geçersiz",
        "poyra.issuer_unavailable" => "Kartın bankası yanıt vermiyor",
        "poyra.connector_unavailable" => "POS yanıt vermiyor",
        "poyra.void_window_closed" => "Gün sonu alındı, iade gerekir",
        "poyra.processing_error" => "İşlem hatası",
        _ => unifiedCode,
    };

    public static string PaymentStatus(string status)
        => Enum.TryParse<PaymentStatus>(status, ignoreCase: true, out var parsed)
            ? PaymentStatus(parsed)
            : status switch
            {
                "requires_action" => "3D bekleniyor",
                _ => status,
            };

    public static string StatusClass(string status)
        => Enum.TryParse<PaymentStatus>(status, ignoreCase: true, out var parsed)
            ? StatusClass(parsed)
            : status == "requires_action" ? "wait" : "info";

    public static string StatementStatus(string status) => status switch
    {
        "imported" => "İçe aktarıldı",
        "matching" => "Eşleştiriliyor",
        "matched" => "Eşleşti",
        _ => status,
    };

    public static string StatementStatusClass(string status) => status switch
    {
        "matched" => "ok",
        "matching" => "wait",
        _ => "info",
    };

    public static string Health(string health) => health switch
    {
        "healthy" => "Sağlıklı",
        "degraded" => "Yavaş",
        "down" => "Erişilemiyor",
        _ => health,
    };

    public static string HealthClass(string health) => health switch
    {
        "healthy" => "ok",
        "degraded" => "warn",
        "down" => "err",
        _ => "muted",
    };

    public static string Interval(string unit, int count)
    {
        var (one, each) = unit switch
        {
            "day" => ("Her gün", "günde"),
            "week" => ("Her hafta", "haftada"),
            "month" => ("Her ay", "ayda"),
            "year" => ("Her yıl", "yılda"),
            _ => (unit, unit),
        };
        return count <= 1 ? one : $"{count} {each} bir";
    }

    public static string SubscriptionStatus(string status) => status switch
    {
        "trialing" => "Deneme",
        "active" => "Aktif",
        "past_due" => "Gecikmiş",
        "paused" => "Duraklatıldı",
        "cancelled" => "İptal",
        "unpaid" => "Ödenmedi",
        _ => status,
    };

    public static string InvoiceStatus(string status) => status switch
    {
        "pending" => "Bekliyor",
        "paid" => "Ödendi",
        "retrying" => "Yeniden denenecek",
        "abandoned" => "Vazgeçildi",
        _ => status,
    };
}
