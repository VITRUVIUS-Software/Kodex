using System.Net.Http.Headers;
using Kodex.People;
using Kodex.Platform;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Kodex.Tests.Testing;

/// <summary>Signed-in clients: a person with an access key, or a VITRUVIUS token.</summary>
public static class Api
{
    /// <summary>Configuration that switches VITRUVIUS sign-in on, trusting <see cref="TestTokens"/>.</summary>
    public static Dictionary<string, string?> Sso() => new() { ["Kodex:Identity:Authority"] = TestTokens.Issuer };

    /// <summary>An admitted person with a fresh access key.</summary>
    public static async Task<(Id Id, string Key)> AddPersonAsync(this WebApplicationFactory<Program> app, string name, bool admin = false)
    {
        var (key, hash, hint) = AccessKeys.New();
        var person = new Person { Name = name, Admin = admin, Admitted = true, KeyHash = hash, KeyHint = hint, CreatedAt = DateTimeOffset.UtcNow };
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<KodexDbContext>();
        database.Add(person);
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        return (person.Id, key);
    }

    /// <summary>A client that sends <paramref name="bearer"/> (an access key or a token) with every request.</summary>
    public static HttpClient Client(this WebApplicationFactory<Program> app, string bearer)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return client;
    }
}
