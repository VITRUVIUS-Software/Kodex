using Kodex.Library;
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
        modelBuilder.Entity<Document>(document =>
        {
            document.ToTable("documents", t => t.HasCheckConstraint("ck_documents_status", "status in ('indexed', 'scan', 'unsupported', 'missing')"));
            document.HasKey(d => d.Id);
            // A plain file has no entry: nulls must collide too, or a file could be listed twice.
            document.HasIndex(d => new { d.Path, d.Entry }).IsUnique().AreNullsDistinct(false);
            document.HasIndex(d => d.DesignationKey);
        });
        modelBuilder.Entity<Page>(page =>
        {
            page.ToTable("pages");
            page.HasKey(p => new { p.DocumentId, p.Number });
            page.HasOne<Document>().WithMany().HasForeignKey(p => p.DocumentId).OnDelete(DeleteBehavior.Restrict);
            // Filled by the scanner with setweight(designation, A) || setweight(title, B) || setweight(text, D).
            page.Property(p => p.Search).HasColumnType("tsvector");
            page.HasIndex(p => p.Search).HasMethod("gin");
        });
    }
}
