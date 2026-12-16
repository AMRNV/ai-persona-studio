using System.Security.Cryptography;
using System.Text;

namespace PersonaStudio.Infrastructure.Webhooks;

/// <summary>
/// Verifies Meta webhook payloads: header <c>X-Hub-Signature-256: sha256=&lt;hex HMAC of body with app secret&gt;</c>.
/// Webhook endpoints have no cookie auth, so this check is what keeps them safe (ADR-0009).
/// </summary>
public static class MetaSignatureVerifier
{
    private const string Prefix = "sha256=";

    public static bool IsValid(ReadOnlySpan<byte> body, string? signatureHeader, string appSecret)
    {
        if (string.IsNullOrEmpty(signatureHeader)
            || string.IsNullOrEmpty(appSecret)
            || !signatureHeader.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signatureHeader.AsSpan(Prefix.Length));
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    public static string Sign(ReadOnlySpan<byte> body, string appSecret) =>
        Prefix + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body));
}
