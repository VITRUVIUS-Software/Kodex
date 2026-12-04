using Kodex.Platform;
using Microsoft.EntityFrameworkCore;

namespace Kodex;

public sealed class KodexDbContext : DbContext
{
    public const string Schema = "kodex";

    public KodexDbContext(DbContextOptions<KodexDbContext> options)
        : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Id>().HaveConversion<IdConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
    }
}
