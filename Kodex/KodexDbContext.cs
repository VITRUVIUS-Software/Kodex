using Kodex.Library;
using Kodex.Marks;
using Kodex.Packs;
using Kodex.People;
using Kodex.Platform;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kodex;

public sealed class KodexDbContext : DbContext, IDataProtectionKeyContext
{
    public const string Schema = "kodex";

    public KodexDbContext(DbContextOptions<KodexDbContext> options)
        : base(options)
    {
    }

    /// <summary>What the browser cookies are encrypted with.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Id>().HaveConversion<IdConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<Document>(document =>
        {
            document.ToTable("documents", t =>
            {
                t.HasCheckConstraint("ck_documents_status", "status in ('indexed', 'scan', 'unsupported', 'missing')");
                t.HasCheckConstraint("ck_documents_validity", "validity in ('in-force', 'replaced', 'withdrawn')");
                t.HasCheckConstraint("ck_documents_replaced_by", "(validity = 'replaced') = (replaced_by is not null)");
                t.HasCheckConstraint("ck_documents_ocr", "ocr in ('done', 'failed')");
            });
            document.HasKey(d => d.Id);
            document.Property(d => d.Validity).HasDefaultValue(Document.InForce);
            document.Property(d => d.ReplacedBy).HasMaxLength(Document.ReplacedByLength);
            document.Property(d => d.ValidityNote).HasMaxLength(Document.ValidityNoteLength);
            document.HasOne<Person>().WithMany().HasForeignKey(d => d.ValiditySetBy).OnDelete(DeleteBehavior.Restrict);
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
        modelBuilder.Entity<Passage>(passage =>
        {
            passage.ToTable("passages");
            passage.HasKey(p => new { p.DocumentId, p.Page, p.Number });
            passage.HasOne<Document>().WithMany().HasForeignKey(p => p.DocumentId).OnDelete(DeleteBehavior.Restrict);
            passage.Property(p => p.Embedding).HasColumnType($"vector({Embeddings.Dimensions})");
            passage.HasIndex(p => p.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
        });
        modelBuilder.Entity<Person>(person =>
        {
            person.ToTable("people");
            person.HasKey(p => p.Id);
            // Every request with a key looks it up by hash; nulls (no key) do not collide.
            person.HasIndex(p => p.KeyHash).IsUnique();
            // One person per VITRUVIUS account: two first requests at once must not make two.
            person.HasIndex(p => p.AccountId).IsUnique();
        });
        modelBuilder.Entity<Mark>(mark =>
        {
            mark.ToTable("marks", t =>
            {
                t.HasCheckConstraint("ck_marks_visibility", "visibility in ('private', 'organization', 'people')");
                t.HasCheckConstraint("ck_marks_shared_with", "visibility = 'people' or cardinality(shared_with) = 0");
                t.HasCheckConstraint("ck_marks_organization", "visibility = 'organization' or organization_id is null");
            });
            mark.HasKey(m => m.Id);
            // Documents and people are never deleted (missing, removed), so a mark never loses what it points to.
            mark.HasOne<Document>().WithMany().HasForeignKey(m => m.DocumentId).OnDelete(DeleteBehavior.Restrict);
            mark.HasOne<Person>().WithMany().HasForeignKey(m => m.OwnerId).OnDelete(DeleteBehavior.Restrict);
            mark.PrimitiveCollection(m => m.SharedWith).ElementType().HasConversion<IdConverter>();
            mark.Property(m => m.Quote).HasMaxLength(Mark.QuoteLength);
            mark.Property(m => m.Note).HasMaxLength(Mark.NoteLength);
            mark.HasIndex(m => new { m.DocumentId, m.Page });
            mark.HasIndex(m => m.OwnerId);
        });
        modelBuilder.Entity<Favorite>(favorite =>
        {
            favorite.ToTable("favorites");
            favorite.HasKey(f => new { f.PersonId, f.DocumentId });
            favorite.HasOne<Person>().WithMany().HasForeignKey(f => f.PersonId).OnDelete(DeleteBehavior.Restrict);
            favorite.HasOne<Document>().WithMany().HasForeignKey(f => f.DocumentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Pack>(pack =>
        {
            pack.ToTable("packs", t =>
            {
                t.HasCheckConstraint("ck_packs_visibility", "visibility in ('private', 'organization', 'people', 'everyone')");
                t.HasCheckConstraint("ck_packs_shared_with", "visibility = 'people' or cardinality(shared_with) = 0");
                t.HasCheckConstraint("ck_packs_organization", "visibility = 'organization' or organization_id is null");
                // A pack «для всех» belongs to the administrators; every other pack to one person.
                t.HasCheckConstraint("ck_packs_owner", "(owner_id is null) = (visibility = 'everyone')");
            });
            pack.HasKey(p => p.Id);
            pack.HasOne<Person>().WithMany().HasForeignKey(p => p.OwnerId).OnDelete(DeleteBehavior.Restrict);
            pack.PrimitiveCollection(p => p.SharedWith).ElementType().HasConversion<IdConverter>();
            pack.Property(p => p.Name).HasMaxLength(Pack.NameLength);
            pack.HasIndex(p => p.OwnerId);
        });
        modelBuilder.Entity<PackDocument>(entry =>
        {
            entry.ToTable("pack_documents");
            entry.HasKey(e => new { e.PackId, e.DocumentId });
            // The rows go with their pack; documents and people are never deleted.
            entry.HasOne<Pack>().WithMany().HasForeignKey(e => e.PackId).OnDelete(DeleteBehavior.Cascade);
            entry.HasOne<Document>().WithMany().HasForeignKey(e => e.DocumentId).OnDelete(DeleteBehavior.Restrict);
            entry.HasOne<Person>().WithMany().HasForeignKey(e => e.AddedBy).OnDelete(DeleteBehavior.Restrict);
            entry.HasIndex(e => e.DocumentId);
        });
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
        modelBuilder.Entity<Settings>(settings =>
        {
            // One row: the key can only be 1, and migrate creates it, so the service never runs without settings.
            settings.ToTable("settings", t =>
            {
                t.HasCheckConstraint("ck_settings_single", "id = 1");
                t.HasCheckConstraint("ck_settings_sso_access", "sso_access in ('all', 'list')");
            });
            settings.HasKey(s => s.Id);
            settings.Property(s => s.Id).ValueGeneratedNever();
            settings.HasData(new Settings());
        });
    }
}
