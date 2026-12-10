using System.Security.Cryptography;
using System.Text;

namespace Poyra.Api.Infrastructure;

/// <summary>
/// Gizli değerleri (platform anahtarı, oturum çerezi) sabit zamanda karşılaştırır.
/// </summary>
internal static class SecretComparer
{
    /// <summary>
    /// İki tarafın SHA-256 özetini karşılaştırır. <see cref="CryptographicOperations.FixedTimeEquals"/>
    /// farklı uzunluktaki girdilerde hemen döner ve anahtarın uzunluğunu sızdırır; özetler
    /// hep 32 bayt olduğundan süre girdinin uzunluğundan bağımsız kalır.
    /// </summary>
    public static bool FixedTimeEquals(string provided, string expected)
        => CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(provided)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
