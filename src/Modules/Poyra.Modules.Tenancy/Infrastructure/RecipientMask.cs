namespace Poyra.Modules.Tenancy.Infrastructure;

/// <summary>
/// Günlüğe yazılan alıcı bilgisini maskeler: kim olduğu ayırt edilebilsin ama kişisel
/// veri (KVKK) günlükte açık kalmasın.
/// </summary>
internal static class RecipientMask
{
    /// <summary><c>ayse@ornek.com</c> → <c>a***@ornek.com</c></summary>
    public static string Email(string email)
    {
        var at = email.IndexOf('@');
        return at <= 0 ? "***" : $"{email[0]}***{email[at..]}";
    }

    /// <summary><c>+905321234567</c> → <c>***4567</c></summary>
    public static string Phone(string phone)
        => phone.Length <= 4 ? "***" : $"***{phone[^4..]}";
}
