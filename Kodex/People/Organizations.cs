using System.Net.Http.Headers;
using System.Text.Json;
using Kodex.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Kodex.People;

/// <summary>An organization of VITRUVIUS sign-in; <paramref name="Members"/> are account ids (<see cref="Person.AccountId"/>).</summary>
public sealed record Organization(Id Id, string Name, string[] Members);

/// <summary>
/// The organizations people work in. Asked from the sign-in server with this instance's own secret, not taken from a token:
/// a person who left must stop seeing their colleagues' things soon, whatever cookie or access key they still hold.
/// Without the secret the whole instance is one organization: an organization's own Kodex.
/// </summary>
public sealed class Organizations(IConfiguration configuration, IHttpClientFactory clients, IMemoryCache cache, TimeProvider time, KodexDbContext database, ILogger<Organizations> logger)
{
    public const string HttpClient = "identity";

    private const string Scope = "identity.organizations";

    private static readonly TimeSpan fresh = TimeSpan.FromMinutes(1);

    // The sign-in server may restart without everyone's shared things blinking out.
    private static readonly TimeSpan keep = TimeSpan.FromHours(1);

    private sealed record Known(IReadOnlyList<Organization> List, DateTimeOffset AnsweredAt, DateTimeOffset AskedAt);

    private sealed record Token(string Access_token, int Expires_in);

    /// <summary>Whether organizations come from the sign-in server.</summary>
    public static bool Enabled(IConfiguration configuration) =>
        Identity.AuthorityOf(configuration) is not null && configuration["Kodex:Identity:ServerClientId"] is { Length: > 0 };

    /// <summary>The organizations of <paramref name="person"/>; null = the whole instance is one. Empty for an anonymous reader and a person without an account.</summary>
    public async Task<IReadOnlyList<Organization>?> OfAsync(Id? person, CancellationToken cancellationToken)
    {
        if (!Enabled(configuration))
        {
            return null;
        }
        // The account goes into an address: only an id is one.
        if (person is not { } id
            || !Id.TryParse(await database.Set<Person>().Where(p => p.Id == id).Select(p => p.AccountId).SingleOrDefaultAsync(cancellationToken), out var account))
        {
            return [];
        }
        var now = time.GetUtcNow();
        var key = (typeof(Organizations), account);
        var known = cache.Get<Known>(key);
        if (known is null || now - known.AskedAt >= fresh)
        {
            try
            {
                known = new(await AskAsync(account, cancellationToken), now, now);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                logger.LogWarning(e, "The sign-in server did not say which organizations an account works in.");
                // Asked again in a minute, not on every request: each would wait for the timeout.
                known = new(known?.List ?? [], known?.AnsweredAt ?? now, now);
            }
            cache.Set(key, known, keep);
        }
        return now - known.AnsweredAt < keep ? known.List : [];
    }

    private async Task<IReadOnlyList<Organization>> AskAsync(Id account, CancellationToken cancellationToken)
    {
        var authority = Identity.AuthorityOf(configuration)!.TrimEnd('/');
        var client = clients.CreateClient(HttpClient);
        var tokenKey = (typeof(Organizations), "token");
        if (cache.Get<string>(tokenKey) is not { } token)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = configuration["Kodex:Identity:ServerClientId"]!,
                ["client_secret"] = configuration["Kodex:Identity:ServerSecret"] ?? "",
                ["scope"] = Scope,
            });
            using var answer = await client.PostAsync(authority + "/connect/token", form, cancellationToken);
            answer.EnsureSuccessStatusCode();
            var issued = await answer.Content.ReadFromJsonAsync<Token>(cancellationToken) ?? throw new JsonException("No token.");
            token = issued.Access_token;
            cache.Set(tokenKey, token, TimeSpan.FromSeconds(Math.Max(issued.Expires_in - 60, 1)));
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{authority}/api/accounts/{account}/organizations");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // The server's keys may have changed: the next try gets a new token.
            cache.Remove(tokenKey);
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Organization[]>(cancellationToken) ?? throw new JsonException("No organizations.");
    }
}
