using System.Net;
using System.Text.Json.Nodes;
using Kodex.Library;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Kodex.Tests.Testing;

/// <summary>Tests that scan share one index, so they run one after another; each starts from an empty index.</summary>
[CollectionDefinition(nameof(LibraryApp))]
public sealed class LibraryCollection;

/// <summary>The service over a <see cref="LibraryFolder"/>, for tests that scan and then read through the API.</summary>
public sealed class LibraryApp : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly KodexDatabase database;
    private readonly WebApplicationFactory<Program> app;
    private HttpClient? client;

    private LibraryApp(KodexDatabase database, Action<IServiceCollection>? configure, Dictionary<string, string?>? settings)
    {
        this.database = database;
        this.app = database.App(configure, new(settings ?? []) { ["Kodex:Library"] = this.Folder.Path });
    }

    public LibraryFolder Folder { get; } = new();

    public HttpClient Client => this.client ??= this.app.CreateClient();

    public WebApplicationFactory<Program> App => this.app;

    /// <summary>Empties the index and sets anonymous reading before the app answers anything, so no stale settings are cached.</summary>
    public static async Task<LibraryApp> StartAsync(KodexDatabase database, bool anonymousRead, Action<IServiceCollection>? configure = null, Dictionary<string, string?>? settings = null)
    {
        await database.QueryAsync<int>($"delete from kodex.pack_documents; delete from kodex.packs; delete from kodex.marks; delete from kodex.favorites; delete from kodex.passages; delete from kodex.pages; delete from kodex.documents; update kodex.settings set anonymous_read = {anonymousRead}; select 0");
        return new LibraryApp(database, configure, settings);
    }

    /// <summary>Scans; scans are not recognized unless <paramref name="setup"/> gives the scanner a recognizer.</summary>
    public async Task<ScanSummary> ScanAsync(Action<LibraryScanner>? setup = null)
    {
        await using var scope = this.app.Services.CreateAsyncScope();
        var scanner = scope.ServiceProvider.GetRequiredService<LibraryScanner>();
        scanner.CanRecognize = () => false;
        setup?.Invoke(scanner);
        return await scanner.RunAsync(Ct);
    }

    public async Task<string> IdOf(string sha) => (await this.database.QueryAsync<Guid>($"select id from kodex.documents where sha256 = '{sha}'")).ToString();

    public Task ExecuteAsync(string sql) => this.database.QueryAsync<int>(sql + "; select 0");

    public Task<HttpResponseMessage> GetAsync(string path) => this.Client.GetAsync(path, Ct);

    public async Task<JsonArray> SearchAsync(string query)
    {
        using var response = await this.GetAsync("/api/norms/search?q=" + Uri.EscapeDataString(query));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsArray();
    }

    public async ValueTask DisposeAsync()
    {
        this.client?.Dispose();
        await this.app.DisposeAsync();
        this.Folder.Dispose();
    }
}
