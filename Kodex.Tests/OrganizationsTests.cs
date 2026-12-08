using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.People;
using Kodex.Platform;
using Kodex.Tests.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kodex.Tests;

/// <summary>An instance open to many organizations: what is shared stays inside the one it was shared with.</summary>
[Collection(nameof(LibraryApp))]
public sealed class OrganizationsTests(KodexDatabase database) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Clock clock = new();
    private readonly SignInServer server = new();
    private readonly string a = Guid.NewGuid().ToString();
    private readonly string b = Guid.NewGuid().ToString();
    private readonly string stranger = Guid.NewGuid().ToString();
    private readonly Guid works = Guid.NewGuid();
    private readonly Guid second = Guid.NewGuid();
    private WebApplicationFactory<Program> app = null!;

    public async ValueTask InitializeAsync()
    {
        await database.QueryAsync<int>($"update kodex.settings set sso_access = '{Settings.SsoAll}', anonymous_read = false; select 0");
        this.server.Members[this.works] = [this.a, this.b];
        this.server.Members[this.second] = [this.stranger];
        this.app = this.App(true);
        foreach (var account in new[] { this.a, this.b, this.stranger })
        {
            await this.GetAsync(account, "/api/me");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await this.app.DisposeAsync();
        await database.QueryAsync<int>($"update kodex.settings set sso_access = '{Settings.SsoList}'; select 0");
    }

    [Fact]
    public async Task Shared_with_the_organization_is_seen_by_colleagues_only()
    {
        var pack = await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization" });

        Assert.True(await this.SeesAsync(this.a, pack));
        Assert.True(await this.SeesAsync(this.b, pack));
        Assert.False(await this.SeesAsync(this.stranger, pack));
        await this.ExpectAsync(this.stranger, "/api/norms/sections?pack=" + pack, HttpStatusCode.NotFound);
        await this.ExpectAsync(this.b, "/api/norms/sections?pack=" + pack, HttpStatusCode.OK);
        Assert.Equal([this.works.ToString()], (await this.GetAsync(this.a, "/api/me"))["organizations"]!.AsArray().Select(o => (string?)o!["id"]));
    }

    [Fact]
    public async Task Who_works_in_two_places_says_which_and_the_other_does_not_see_it()
    {
        this.server.Members[this.second] = [this.a, this.stranger];
        this.clock.Now += TimeSpan.FromMinutes(2);

        await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization" }, HttpStatusCode.BadRequest);
        await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization", organizationId = Guid.NewGuid() }, HttpStatusCode.BadRequest);
        var pack = await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization", organizationId = this.works });

        Assert.True(await this.SeesAsync(this.b, pack));
        Assert.False(await this.SeesAsync(this.stranger, pack));
    }

    [Fact]
    public async Task Who_left_stops_seeing_it_in_a_minute_even_with_an_access_key()
    {
        var pack = await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization" });
        var (key, hash, _) = AccessKeys.New();
        await database.QueryAsync<int>($"update kodex.people set key_hash = '{hash}' where account_id = '{this.b}'; select 0");
        Assert.True(await this.SeesAsync(key, pack));

        this.server.Members[this.works] = [this.a];
        this.clock.Now += TimeSpan.FromMinutes(1);

        Assert.False(await this.SeesAsync(key, pack));
    }

    [Fact]
    public async Task Owner_who_left_still_changes_their_thing_and_it_stays_with_the_organization()
    {
        var pack = await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization" });
        this.server.Members[this.works] = [this.b];
        this.clock.Now += TimeSpan.FromMinutes(1);

        using var client = this.Client(this.a);
        using var renamed = await client.PatchAsJsonAsync("/api/packs/" + pack, new { name = "Узлы 2", visibility = "organization", organizationId = this.works }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        Assert.True(await this.SeesAsync(this.b, pack));
        await this.ShareAsync(this.a, new { name = "Новый", visibility = "organization" }, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_colleagues_are_listed_and_named()
    {
        var (me, colleague, other) = (await this.IdAsync(this.a), await this.IdAsync(this.b), await this.IdAsync(this.stranger));

        Assert.Equal(new[] { me, colleague }.Order(), await this.PeopleAsync(this.a));
        await this.ShareAsync(this.a, new { name = "Узлы", visibility = "people", sharedWith = new[] { other } }, HttpStatusCode.BadRequest);
        await this.ShareAsync(this.a, new { name = "Узлы", visibility = "people", sharedWith = new[] { colleague } });

        // Left since: still offered to the one who named them, so they can be taken off.
        this.server.Members[this.works] = [this.a];
        this.clock.Now += TimeSpan.FromMinutes(1);
        Assert.Equal(new[] { me, colleague }.Order(), await this.PeopleAsync(this.a));
        Assert.Empty(await this.PeopleAsync(this.b));
    }

    [Fact]
    public async Task Silent_sign_in_server_is_forgiven_for_an_hour()
    {
        var pack = await this.ShareAsync(this.a, new { name = "Узлы", visibility = "organization" });
        Assert.True(await this.SeesAsync(this.b, pack));
        this.server.Down = true;

        this.clock.Now += TimeSpan.FromMinutes(59);
        Assert.True(await this.SeesAsync(this.b, pack));
        this.clock.Now += TimeSpan.FromMinutes(1);
        Assert.False(await this.SeesAsync(this.b, pack));
        Assert.True(await this.SeesAsync(this.a, pack));
    }

    [Fact]
    public async Task Shared_with_the_whole_instance_does_not_open_when_organizations_come_or_go()
    {
        string before;
        await using (var whole = this.App(false))
        {
            using var client = whole.Client(TestTokens.For(this.a));
            using var made = await client.PostAsJsonAsync("/api/packs", new { name = "Старый", visibility = "organization" }, Ct);
            before = (string)(await made.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"]!;
            var inside = await this.ShareAsync(this.a, new { name = "Новый", visibility = "organization" });
            using var other = whole.Client(TestTokens.For(this.stranger));
            var seen = (await other.GetFromJsonAsync<JsonArray>("/api/packs", Ct))!.Select(p => (string?)p!["id"]).ToList();
            Assert.Contains(before, seen);
            Assert.DoesNotContain(inside, seen);
        }

        Assert.True(await this.SeesAsync(this.a, before));
        Assert.False(await this.SeesAsync(this.b, before));
    }

    [Fact]
    public void Half_a_setting_does_not_start()
    {
        using var half = database.App(settings: new(Api.Sso()) { ["Kodex:Identity:ServerClientId"] = "kodex-server" });
        Assert.ThrowsAny<InvalidOperationException>(() => half.CreateClient());
    }

    private WebApplicationFactory<Program> App(bool organizations)
    {
        var settings = Api.Sso();
        if (organizations)
        {
            settings["Kodex:Identity:ServerClientId"] = "kodex-server";
            settings["Kodex:Identity:ServerSecret"] = "test";
        }
        return database.App(
            services =>
            {
                services.AddHttpClient(Organizations.HttpClient).ConfigurePrimaryHttpMessageHandler(() => this.server);
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(this.clock));
            },
            settings);
    }

    private HttpClient Client(string who) => this.app.Client(who.StartsWith("kdx_", StringComparison.Ordinal) ? who : TestTokens.For(who));

    private async Task<JsonNode> GetAsync(string who, string path)
    {
        using var client = this.Client(who);
        return (await client.GetFromJsonAsync<JsonNode>(path, Ct))!;
    }

    private async Task ExpectAsync(string who, string path, HttpStatusCode status)
    {
        using var client = this.Client(who);
        using var response = await client.GetAsync(path, Ct);
        Assert.Equal(status, response.StatusCode);
    }

    private async Task<string> IdAsync(string who) => (string)(await this.GetAsync(who, "/api/me"))["id"]!;

    private async Task<IEnumerable<string>> PeopleAsync(string who) => (await this.GetAsync(who, "/api/people")).AsArray().Select(p => (string)p!["id"]!).Order();

    private async Task<bool> SeesAsync(string who, string pack) => (await this.GetAsync(who, "/api/packs")).AsArray().Any(p => (string?)p!["id"] == pack);

    private async Task<string> ShareAsync(string who, object body, HttpStatusCode status = HttpStatusCode.Created)
    {
        using var client = this.Client(who);
        using var response = await client.PostAsJsonAsync("/api/packs", body, Ct);
        Assert.Equal(status, response.StatusCode);
        return (string?)(await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"] ?? "";
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => this.Now;
    }

    /// <summary>The two answers of VITRUVIUS sign-in that Kodex asks for.</summary>
    private sealed class SignInServer : HttpMessageHandler
    {
        public Dictionary<Guid, string[]> Members { get; } = [];

        public bool Down { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (this.Down)
            {
                throw new HttpRequestException("down");
            }
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/connect/token")
            {
                return Answer(new { access_token = "server", token_type = "Bearer", expires_in = 600 });
            }
            Assert.Equal("Bearer server", request.Headers.Authorization!.ToString());
            var account = path.Split('/')[3];
            return Answer(this.Members.Where(o => o.Value.Contains(account)).Select(o => new { id = o.Key, name = "ТОО", members = o.Value }));
        }

        private static Task<HttpResponseMessage> Answer(object body) => Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(body) });
    }
}
