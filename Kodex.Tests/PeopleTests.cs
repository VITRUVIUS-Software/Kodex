using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kodex.People;
using Kodex.Tests.Testing;

namespace Kodex.Tests;

// Changes the settings row, so it runs apart from the other tests that read it.
[Collection(nameof(LibraryApp))]
public sealed class PeopleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;

    public PeopleTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Key_signs_a_person_in()
    {
        await using var app = this.database.App();
        var (id, key) = await app.AddPersonAsync("Айгуль Сапарова");
        using var client = app.Client(key);

        var me = await ReadAsync(client, "/api/me", HttpStatusCode.OK);
        Assert.Equal(id.ToString(), me["id"]!.GetValue<string>());
        Assert.Equal("Айгуль Сапарова", me["name"]!.GetValue<string>());
        Assert.False(me["admin"]!.GetValue<bool>());

        var people = (await ReadAsync(client, "/api/people", HttpStatusCode.OK)).AsArray();
        Assert.Contains(people, p => p!["id"]!.GetValue<string>() == id.ToString() && p["name"]!.GetValue<string>() == "Айгуль Сапарова");
        Assert.Equal(1, await this.database.QueryAsync<long>($"select count(*) from kodex.people where id = '{id}' and last_seen_at is not null"));

        using var anonymous = app.CreateClient();
        using var refused = await anonymous.GetAsync("/api/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Wrong_or_revoked_key_is_401()
    {
        // Open reading must not let a bad key through as an anonymous reader: the client has to learn the key is dead.
        await this.SetAsync("anonymous_read = true");
        await using var app = this.database.App();
        var (id, key) = await app.AddPersonAsync("Отозванный");
        using var wrong = app.Client(AccessKeys.New().Key);
        using var revoked = app.Client(key);
        await ReadAsync(revoked, "/api/me", HttpStatusCode.OK);

        await this.database.QueryAsync<int>($"update kodex.people set key_hash = null where id = '{id}'; select 0");

        foreach (var client in new[] { wrong, revoked })
        {
            foreach (var path in new[] { "/api/me", "/api/people", "/api/norms/search?q=x" })
            {
                using var response = await client.GetAsync(path, Ct);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
        }
    }

    [Fact]
    public async Task Removed_person_is_401()
    {
        await this.SetAsync("anonymous_read = true");
        await using var app = this.database.App();
        var (id, key) = await app.AddPersonAsync("Уволенный");
        using var client = app.Client(key);
        await ReadAsync(client, "/api/me", HttpStatusCode.OK);

        await this.database.QueryAsync<int>($"update kodex.people set removed = true where id = '{id}'; select 0");

        foreach (var path in new[] { "/api/me", "/api/norms/search?q=x" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Sso_list_mode_creates_a_waiting_person()
    {
        // Open reading too: a person waiting for admission is still refused, not treated as anonymous.
        await this.SetAsync($"sso_access = '{Settings.SsoList}', anonymous_read = true");
        await using var app = this.database.App(settings: Api.Sso());
        var account = Guid.NewGuid().ToString();
        using var client = app.Client(TestTokens.For(account));

        foreach (var path in new[] { "/api/me", "/api/people", "/api/norms/search?q=x" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("\"not-admitted\"", await response.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(1, await this.database.QueryAsync<long>($"select count(*) from kodex.people where account_id = '{account}' and name = '{account}' and not admitted"));

        // A server token (no amr) or another kind of token is no person.
        foreach (var token in new[] { TestTokens.For(account, amr: ""), TestTokens.For(account, type: "JWT"), TestTokens.For(account, audience: "other") })
        {
            using var other = app.Client(token);
            using var response = await other.GetAsync("/api/me", Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Jwt_is_401_when_identity_is_not_configured()
    {
        // Not read as anonymous either: a client signed in with VITRUVIUS must learn this instance does not take it.
        await this.SetAsync($"sso_access = '{Settings.SsoAll}', anonymous_read = true");
        await using var app = this.database.App();
        var account = Guid.NewGuid().ToString();
        using var client = app.Client(TestTokens.For(account));

        foreach (var path in new[] { "/api/me", "/api/norms/search?q=x" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        Assert.Equal(0, await this.database.QueryAsync<long>($"select count(*) from kodex.people where account_id = '{account}'"));
    }

    [Fact]
    public async Task Sso_all_mode_admits_at_once()
    {
        await this.SetAsync($"sso_access = '{Settings.SsoAll}'");
        await using var app = this.database.App(settings: Api.Sso());
        var account = Guid.NewGuid().ToString();
        using var client = app.Client(TestTokens.For(account));

        var me = await ReadAsync(client, "/api/me", HttpStatusCode.OK);
        Assert.Equal(account, me["name"]!.GetValue<string>());
        Assert.False(me["admin"]!.GetValue<bool>());
        // The second request finds the same person.
        Assert.Equal(me["id"]!.GetValue<string>(), (await ReadAsync(client, "/api/me", HttpStatusCode.OK))["id"]!.GetValue<string>());
        Assert.Equal(1, await this.database.QueryAsync<long>($"select count(*) from kodex.people where account_id = '{account}' and admitted"));
    }

    [Fact]
    public async Task Admin_add_command_prints_a_working_key()
    {
        var output = new StringWriter();
        Assert.Equal(0, await AdminCommand.RunAsync(["add", "Главный инженер"], this.database.ConnectionString, output, Ct));
        var key = Regex.Match(output.ToString(), "kdx_[0-9A-Za-z]{32}").Value;
        Assert.NotEqual("", key);

        await using var app = this.database.App();
        using var client = app.Client(key);
        var me = await ReadAsync(client, "/api/me", HttpStatusCode.OK);
        Assert.Equal("Главный инженер", me["name"]!.GetValue<string>());
        Assert.True(me["admin"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Admin_add_command_admits_a_waiting_account()
    {
        await this.SetAsync($"sso_access = '{Settings.SsoList}'");
        await using var app = this.database.App(settings: Api.Sso());
        var account = Guid.NewGuid().ToString();
        using var client = app.Client(TestTokens.For(account));
        using (var waiting = await client.GetAsync("/api/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, waiting.StatusCode);
        }

        Assert.Equal(0, await AdminCommand.RunAsync(["add", "--account", account, "Руководитель"], this.database.ConnectionString, new StringWriter(), Ct));

        var me = await ReadAsync(client, "/api/me", HttpStatusCode.OK);
        Assert.Equal("Руководитель", me["name"]!.GetValue<string>());
        Assert.True(me["admin"]!.GetValue<bool>());
        Assert.Equal(1, await this.database.QueryAsync<long>($"select count(*) from kodex.people where account_id = '{account}'"));

        // A removed person comes back, and the command says so.
        await this.database.QueryAsync<int>($"update kodex.people set removed = true where account_id = '{account}'; select 0");
        var output = new StringWriter();
        Assert.Equal(0, await AdminCommand.RunAsync(["add", "--account", account, "Руководитель"], this.database.ConnectionString, output, Ct));
        Assert.Contains("restored", output.ToString());
        await ReadAsync(client, "/api/me", HttpStatusCode.OK);
    }

    private Task SetAsync(string assignments) =>
        this.database.QueryAsync<int>($"update kodex.settings set {assignments}; select 0");

    private static async Task<JsonNode> ReadAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == response.StatusCode, $"{path}: {(int)response.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }
}
