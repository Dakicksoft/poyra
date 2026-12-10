using System.Security.Cryptography;
using System.Text;

namespace Poyra.Api.Infrastructure;

/// <summary>
/// Idempotency kaydındaki istek özetini üretir. Özet, aynı anahtarla gelen ikinci isteğin
/// ilkiyle AYNI olup olmadığını anlamaya yarar; isteğin kendisi saklanmaz.
///
/// Gövde kart numarası ve CVV içerebilir (confirm-direct). Anahtarsız SHA-256 burada
/// yetmez: kart numarası uzayı küçüktür, gövdenin geri kalanını bilen biri özeti kaba
/// kuvvetle çözebilir (PCI DSS 3.5.1.1 kart numarası özetlerinin anahtarlı olmasını ister).
/// Bu yüzden HMAC-SHA256 kullanılır; anahtar veritabanında değil, sunucu sırrındadır.
/// </summary>
public sealed class IdempotencyRequestHasher(IConfiguration configuration)
{
    // Anahtar ayrımı: kasa anahtarının kendisi değil, ondan bu amaca türetilmiş bir anahtar.
    private static readonly byte[] KeyInfo = "poyra/idempotency-request-hash/v1"u8.ToArray();

    private readonly Lazy<byte[]> _key = new(() =>
    {
        var raw = configuration["Poyra:VaultKey"]
            ?? throw new InvalidOperationException(
                "Poyra:VaultKey tanımlı değil (base64, 32 bayt). Idempotency özeti bunsuz üretilemez.");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromBase64String(raw), 32, info: KeyInfo);
    });

    /// <summary>64 karakterlik küçük harfli hex (sütun uzunluğu 64).</summary>
    public string Hash(string endpoint, string body)
        => Convert.ToHexStringLower(
            HMACSHA256.HashData(_key.Value, Encoding.UTF8.GetBytes($"{endpoint}\n{body}")));
}
