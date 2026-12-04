using System.Net;
using Kodex.Tests.Testing;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Kodex.Tests;

// Sets anonymous reading off in the settings row, so it runs apart from the other tests that read it.
[Collection(nameof(LibraryApp))]
public sealed class WebHostingTests(KodexDatabase database) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string webRoot = Directory.CreateTempSubdirectory("kodex-web-").FullName;
    private WebApplicationFactory<Program> app = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(this.webRoot, "index.html"), "<!doctype html><title>kodex</title>", Ct);
        await File.WriteAllTextAsync(Path.Combine(this.webRoot, "main.js"), "console.log('kodex');", Ct);
        await database.QueryAsync<int>("update kodex.settings set anonymous_read = false; select 0");
        this.app = database.App(settings: new() { ["webroot"] = this.webRoot });
    }

    public async ValueTask DisposeAsync()
    {
        await this.app.DisposeAsync();
        Directory.Delete(this.webRoot, recursive: true);
    }

    [Fact]
    public async Task Deep_link_answers_index_html_anonymously()
    {
        using var response = await this.app.CreateClient().GetAsync($"/documents/{Guid.NewGuid()}?page=83", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.Contains("kodex", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Root_answers_index_html_anonymously()
    {
        using var response = await this.app.CreateClient().GetAsync("/", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("kodex", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Static_file_answers_anonymously()
    {
        using var response = await this.app.CreateClient().GetAsync("/main.js", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.CacheControl);
    }

    [Fact]
    public async Task Unknown_api_path_stays_404_json()
    {
        using var response = await this.app.CreateClient().GetAsync("/api/nope", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("\"not-found\"", await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData("/chunk-OLDHASH.js")]
    [InlineData("/assets/gone.woff2")]
    public async Task Missing_file_is_404_not_401(string path)
    {
        // A tab left open across an upgrade asks for chunks that are gone; that is "not found", not "sign in".
        using var response = await this.app.CreateClient().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Api_path_with_a_dot_stays_the_api_404()
    {
        using var response = await this.app.CreateClient().GetAsync("/api/nope.json", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Api_keeps_its_auth()
    {
        using var response = await this.app.CreateClient().GetAsync("/api/norms/search?q=x", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_is_not_swallowed()
    {
        using var response = await this.app.CreateClient().GetAsync("/health", Ct);

        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Ct));
    }
}
