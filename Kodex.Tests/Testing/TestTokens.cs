using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Kodex.Tests.Testing;

/// <summary>Sign-in tokens as the VITRUVIUS server would sign them, with a key only the tests know.</summary>
public static class TestTokens
{
    public const string Issuer = "https://id.test/";

    // The key is made once per test run; KodexDatabase.App trusts exactly this key.
    public static readonly RsaSecurityKey Key = new(RSA.Create(2048)) { KeyId = "test" };

    /// <summary>An identity token, what the browser sign-in gets for its code.</summary>
    public static string Identity(string account, string client, string? nonce, string? email)
    {
        var claims = new Dictionary<string, object> { ["sub"] = account, ["nonce"] = nonce ?? "" };
        if (email is not null)
        {
            claims["email"] = email;
        }
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = client,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>An access token. An empty <paramref name="amr"/> leaves the claim out, as a server token has none.</summary>
    public static string For(string account, string amr = "pwd", string audience = "kodex", string type = "at+jwt")
    {
        var claims = new Dictionary<string, object> { ["sub"] = account };
        if (amr != "")
        {
            claims["amr"] = new[] { amr };
        }
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            TokenType = type,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.RsaSha256),
        });
    }
}
