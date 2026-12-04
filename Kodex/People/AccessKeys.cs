using System.Security.Cryptography;
using System.Text;

namespace Kodex.People;

/// <summary>Access keys: shown once, stored only as a hash.</summary>
public static class AccessKeys
{
    public const string Prefix = "kdx_";

    private const string Base62 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>A new key: <c>kdx_</c> and 32 random base62 characters (190 bits), its hash and its last 4 characters.</summary>
    public static (string Key, string Hash, string Hint) New()
    {
        var key = Prefix + RandomNumberGenerator.GetString(Base62, 32);
        return (key, Hash(key), key[^4..]);
    }

    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>Compares in constant time, so the answer's timing tells nothing about how much of a hash matched.</summary>
    public static bool Matches(string hash, string? stored) =>
        stored is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(stored));
}
