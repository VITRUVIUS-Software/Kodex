using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Kodex.Tests.Testing;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Kodex.Tests;

/// <summary>VITRUVIUS sign-in in the browser: the whole redirect flow against a fake token endpoint.</summary>
[Collection(nameof(LibraryApp))]
public sealed class WebSignInTests
{
    private const string PublicUrl = "https://norms.example.kz";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;
    private readonly FakeTokenEndpoint tokens = new();

    public WebSignInTests(KodexDatabase database)
    {
        this.database = database;
    }

    [Fact]
    public async Task Browser_signs_in_and_out()
    {
        await this.SetAsync($"sso_access = '{Settings.SsoAll}'");
        await using var app = this.App();
        using var browser = Browser(app);
        this.tokens.Account = Guid.NewGuid().ToString();
        this.tokens.Email = "aigul@example.kz";

        var authorize = await RedirectAsync(browser, "/api/sign-in?return=%2Fdocuments%2F1%3Fpage%3D2");
        var query = QueryHelpers.ParseQuery(authorize.Query);
        Assert.Equal(PublicUrl + "/api/sign-in/callback", query["redirect_uri"]);
        // Never the kodex scope: a token for our Kodex must not reach another organization's server.
        Assert.Equal("openid email", query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("/documents/1?page=2", (await this.ReturnAsync(browser, query)).OriginalString);

        Assert.Equal("aigul@example.kz", (await this.MeAsync(browser, HttpStatusCode.OK))!["name"]!.GetValue<string>());

        // The cookie outlives the container: its keys are in the database.
        using (var scope = app.Services.CreateScope())
        {
            Assert.NotEmpty(scope.ServiceProvider.GetRequiredService<KodexDbContext>().DataProtectionKeys);
        }

        // The cookie alone does nothing: another site's form or link cannot add the header.
        using (var bare = await browser.GetAsync("/api/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, bare.StatusCode);
        }

        var end = await RedirectAsync(browser, "/api/sign-out");
        var endQuery = QueryHelpers.ParseQuery(end.Query);
        Assert.Equal("/connect/end-session", end.AbsolutePath);
        Assert.Equal(PublicUrl + "/api/sign-out/callback", endQuery["post_logout_redirect_uri"]);
        Assert.NotEmpty(endQuery["id_token_hint"].ToString());
        await this.MeAsync(browser, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Waiting_then_admitted_then_removed_account()
    {
        // Open reading must not hide a sign-in that stopped working.
        await this.SetAsync($"sso_access = '{Settings.SsoList}', anonymous_read = true");
        await using var app = this.App();
        using var browser = Browser(app);
        var account = this.tokens.Account = Guid.NewGuid().ToString();
        await this.SignInAsync(browser);

        Assert.Equal("not-admitted", (await this.MeAsync(browser, HttpStatusCode.Forbidden))!["detail"]!.GetValue<string>());
        await this.database.QueryAsync<int>($"update kodex.people set admitted = true where account_id = '{account}'; select 0");
        await this.MeAsync(browser, HttpStatusCode.OK);
        await this.database.QueryAsync<int>($"update kodex.people set removed = true where account_id = '{account}'; select 0");
        await this.MeAsync(browser, HttpStatusCode.Unauthorized);
        await this.MeAsync(browser, HttpStatusCode.Unauthorized, "/api/norms/search?q=a");

        // And cannot come back by signing in again.
        Assert.Equal("/sign-in?failed=1", (await this.SignInAsync(browser)).OriginalString);
    }

    [Fact]
    public async Task Address_replaces_the_account_id_but_not_a_given_name()
    {
        await this.SetAsync($"sso_access = '{Settings.SsoAll}'");
        await using var app = this.App();
        var account = this.tokens.Account = Guid.NewGuid().ToString();
        // First seen through Studio, without an address.
        using (var studio = app.Client(TestTokens.For(account)))
        {
            Assert.Equal(account, JsonNode.Parse(await studio.GetStringAsync("/api/me", Ct))!["name"]!.GetValue<string>());
        }
        using var browser = Browser(app);
        this.tokens.Email = "first@example.kz";
        await this.SignInAsync(browser);
        Assert.Equal("first@example.kz", (await this.MeAsync(browser, HttpStatusCode.OK))!["name"]!.GetValue<string>());
        await this.database.QueryAsync<int>($"update kodex.people set name = 'Айгуль' where account_id = '{account}'; select 0");
        await this.SignInAsync(browser);
        Assert.Equal("Айгуль", (await this.MeAsync(browser, HttpStatusCode.OK))!["name"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    public async Task Return_address_stays_here(string target)
    {
        await using var app = this.App();
        using var browser = Browser(app);
        this.tokens.Account = Guid.NewGuid().ToString();
        var authorize = await RedirectAsync(browser, "/api/sign-in?return=" + Uri.EscapeDataString(target));
        Assert.Equal("/search", (await this.ReturnAsync(browser, QueryHelpers.ParseQuery(authorize.Query))).OriginalString);
    }

    [Fact]
    public async Task Refused_sign_in_returns_to_the_page()
    {
        await using var app = this.App();
        using var browser = Browser(app);
        var query = QueryHelpers.ParseQuery((await RedirectAsync(browser, "/api/sign-in")).Query);
        var back = await RedirectAsync(browser, "/api/sign-in/callback?error=access_denied&state=" + Uri.EscapeDataString(query["state"]!));
        Assert.Equal("/sign-in?failed=1", back.OriginalString);
    }

    [Fact]
    public async Task Info_offers_the_browser_sign_in_only_with_a_client()
    {
        await using var with = this.App();
        await using var without = this.database.App(settings: Api.Sso());
        Assert.True(JsonNode.Parse(await with.CreateClient().GetStringAsync("/api/info", Ct))!["webSignIn"]!.GetValue<bool>());
        Assert.False(JsonNode.Parse(await without.CreateClient().GetStringAsync("/api/info", Ct))!["webSignIn"]!.GetValue<bool>());
    }

    private WebApplicationFactory<Program> App() => this.database.App(
        services => services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
        {
            var configuration = new OpenIdConnectConfiguration
            {
                Issuer = TestTokens.Issuer,
                AuthorizationEndpoint = "https://id.test/connect/authorize",
                TokenEndpoint = "https://id.test/connect/token",
                EndSessionEndpoint = "https://id.test/connect/end-session",
            };
            configuration.SigningKeys.Add(TestTokens.Key);
            options.Configuration = configuration;
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            options.Backchannel = new HttpClient(this.tokens, disposeHandler: false);
        }),
        new(Api.Sso()) { ["Kodex:Identity:ClientId"] = "kodex-test", ["Kodex:PublicUrl"] = PublicUrl + "/" });

    private static HttpClient Browser(WebApplicationFactory<Program> app) =>
        app.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri(PublicUrl) });

    private async Task<Uri> SignInAsync(HttpClient browser) =>
        await this.ReturnAsync(browser, QueryHelpers.ParseQuery((await RedirectAsync(browser, "/api/sign-in")).Query));

    private Task<Uri> ReturnAsync(HttpClient browser, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query)
    {
        this.tokens.Nonce = query["nonce"];
        return RedirectAsync(browser, "/api/sign-in/callback?code=c&state=" + Uri.EscapeDataString(query["state"]!));
    }

    private async Task<JsonNode?> MeAsync(HttpClient browser, HttpStatusCode expected, string path = "/api/me")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { { "X-Kodex", "1" } } };
        using var response = await browser.SendAsync(request, Ct);
        Assert.Equal(expected, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return body == "" ? null : JsonNode.Parse(body);
    }

    private static async Task<Uri> RedirectAsync(HttpClient browser, string path)
    {
        using var response = await browser.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!;
    }

    private Task SetAsync(string assignments) => this.database.QueryAsync<int>($"update kodex.settings set {assignments}; select 0");

    private sealed class FakeTokenEndpoint : HttpMessageHandler
    {
        public string Account { get; set; } = "";

        public string? Email { get; set; }

        public string? Nonce { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { access_token = "unused", token_type = "Bearer", expires_in = 600, id_token = TestTokens.Identity(this.Account, "kodex-test", this.Nonce, this.Email) }),
            });
    }
}
