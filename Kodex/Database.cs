using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kodex;

public static class Database
{
    public static IServiceCollection AddKodexDatabase(this IServiceCollection services, string? connectionString) =>
        services.AddDbContext<KodexDbContext>(options => options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", KodexDbContext.Schema).UseVector())
            .UseSnakeCaseNamingConvention());

    /// <summary>Applies migrations: deploys run it before the service starts.</summary>
    public static async Task MigrateAsync(string? connectionString, CancellationToken cancellationToken = default)
    {
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.AddConsole())
            .AddKodexDatabase(connectionString)
            .BuildServiceProvider();
        await services.GetRequiredService<KodexDbContext>().Database.MigrateAsync(cancellationToken);
    }
}
