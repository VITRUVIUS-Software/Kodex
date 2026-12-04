using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Kodex.Tests.Testing;

/// <summary>
/// A real PostgreSQL 17 migrated the same way as a deploy.
/// Use it as an assembly fixture: <c>[assembly: AssemblyFixture(typeof(KodexDatabase))]</c>.
/// </summary>
public sealed class KodexDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:17").Build();

    public string ConnectionString => this.postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await this.postgres.StartAsync();
        await Database.MigrateAsync(this.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await this.postgres.DisposeAsync();
    }

    /// <summary>The whole service connected to this database; <paramref name="settings"/> are configuration keys such as <c>Kodex:Library</c>.</summary>
    public WebApplicationFactory<Program> App(Action<IServiceCollection>? configure = null, Dictionary<string, string?>? settings = null)
    {
        // Not Development: that environment reads the developer's user secrets.
        return new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Testing").UseSetting("ConnectionStrings:Kodex", this.ConnectionString);
            // No timed scans: a test scans when it means to, and a background one would hold the scan state.
            host.UseSetting("Kodex:ScanMinutes", "0");
            foreach (var (key, value) in settings ?? [])
            {
                host.UseSetting(key, value);
            }
            host.ConfigureServices(services => configure?.Invoke(services));
        });
    }

    /// <summary>Runs a query on the database directly, for checks the service does not offer.</summary>
    public async Task<T> QueryAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(this.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
