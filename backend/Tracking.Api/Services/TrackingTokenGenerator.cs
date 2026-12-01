using System.Security.Cryptography;

namespace Tracking.Api.Services;

/// <summary>Generates SSE authorization tokens using a CSPRNG.</summary>
public interface ITrackingTokenGenerator
{
    /// <summary>Returns a 43-character unpadded Base64Url token (32 random bytes).</summary>
    string GenerateToken();
}

public sealed class TrackingTokenGenerator : ITrackingTokenGenerator
{
    public string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Centralizes trackToken hashing for Redis key construction.</summary>
public static class TokenHasher
{
    /// <summary>Returns the lowercase hexadecimal SHA-256 of the token ASCII bytes.</summary>
    public static string Hash(string token)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(token);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Validates the token wire format: 43 ASCII Base64Url characters.</summary>
    public static bool IsValidFormat(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length != 43)
        {
            return false;
        }

        foreach (var c in token)
        {
            var valid = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }
}
