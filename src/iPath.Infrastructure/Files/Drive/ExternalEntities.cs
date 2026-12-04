using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Files.Drive;

// STORE1, Google Drive: where a stored blob is in Drive. Drive has ids, not paths: the application's key (cases/{case}/{file}) maps to the Drive file id,
// and a read goes by that id, so a renamed folder never breaks a read. One row per (profile, key). Size and Sha256 are what iPath stored; a read checks them.
public sealed class ExternalBlob
{
    public required string ProfileId { get; set; }

    public required string BlobKey { get; set; }

    public required string FileId { get; set; }

    // The Drive id of the case folder the file is in, and the name it has there (unique inside that folder).
    public required string FolderId { get; set; }

    public required string Name { get; set; }

    public long Size { get; set; }

    public required string Sha256 { get; set; }

    public DateTimeOffset CreatedOn { get; set; }
}

// The folders of the readable layout: root / community / group / case. One row per (profile, kind, entity). SourceName is the name of the community or
// group, or the title of the case, as the folder was last made or renamed from it: a difference to the live name is a pending rename (DriveFolderSync).
public sealed class ExternalFolder
{
    public const string CommunityKind = "Community";
    public const string GroupKind = "Group";
    public const string CaseKind = "Case";

    public required string ProfileId { get; set; }

    public required string Kind { get; set; }

    public Guid EntityId { get; set; }

    public required string FolderId { get; set; }

    public required string ParentFolderId { get; set; }

    // The name in Drive now (with a suffix when a sibling has the same name).
    public required string Name { get; set; }

    public required string SourceName { get; set; }

    public DateTimeOffset CreatedOn { get; set; }

    // A rename or removal that failed: how often, when, and why (a code, never a secret). Retried by the next sync pass.
    public int SyncAttempts { get; set; }

    public DateTimeOffset? SyncFailedOn { get; set; }

    public string? SyncError { get; set; }
}

internal sealed class ExternalBlobConfiguration : IEntityTypeConfiguration<ExternalBlob>
{
    public void Configure(EntityTypeBuilder<ExternalBlob> builder)
    {
        builder.HasKey(b => new { b.ProfileId, b.BlobKey });
        builder.Property(b => b.ProfileId).HasMaxLength(50);
        builder.Property(b => b.BlobKey).HasMaxLength(200);
        builder.Property(b => b.FileId).HasMaxLength(200).IsRequired();
        builder.Property(b => b.FolderId).HasMaxLength(200).IsRequired();
        builder.Property(b => b.Name).HasMaxLength(300).IsRequired();
        builder.Property(b => b.Sha256).HasMaxLength(64).IsRequired();
        builder.HasIndex(b => new { b.ProfileId, b.FolderId });
    }
}

internal sealed class ExternalFolderConfiguration : IEntityTypeConfiguration<ExternalFolder>
{
    public void Configure(EntityTypeBuilder<ExternalFolder> builder)
    {
        builder.HasKey(f => new { f.ProfileId, f.Kind, f.EntityId });
        builder.Property(f => f.ProfileId).HasMaxLength(50);
        builder.Property(f => f.Kind).HasMaxLength(20);
        builder.Property(f => f.FolderId).HasMaxLength(200).IsRequired();
        builder.Property(f => f.ParentFolderId).HasMaxLength(200).IsRequired();
        builder.Property(f => f.Name).HasMaxLength(300).IsRequired();
        builder.Property(f => f.SourceName).HasMaxLength(300).IsRequired();
        builder.Property(f => f.SyncError).HasMaxLength(200);
        builder.HasIndex(f => new { f.ProfileId, f.ParentFolderId });
    }
}

// STORE3: "something about this case changed" (one row per save that touched it, never updated, so two saves never clash). The case.json job collapses the
// rows of a case into one write and deletes exactly the rows it saw, so a change that commits while it writes stays queued. Only written while a profile
// keeps a case.json (the catalog says so); a case without any row yet is found by the job from the database (ExternalCaseJson), so nothing depends on this table alone.
public sealed class CaseJsonChange
{
    public Guid Id { get; set; }

    public Guid CaseId { get; set; }

    public DateTimeOffset ChangedOn { get; set; }
}

// STORE3: the state of the case.json of one case in one profile. Written by the job only (one writer), so the primary key is safe. A case of a Drive profile
// without a row here has never been written: that is the job's backlog (the backfill after a profile was assigned or the setting switched on).
public sealed class ExternalCaseJson
{
    public required string ProfileId { get; set; }

    public Guid CaseId { get; set; }

    public DateTimeOffset? WrittenOn { get; set; }

    // SHA-256 of the last content written: an unchanged content is not sent again.
    public string? Sha256 { get; set; }

    public int SyncAttempts { get; set; }

    public DateTimeOffset? SyncFailedOn { get; set; }

    public string? SyncError { get; set; }
}

internal sealed class CaseJsonChangeConfiguration : IEntityTypeConfiguration<CaseJsonChange>
{
    public void Configure(EntityTypeBuilder<CaseJsonChange> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.HasIndex(c => c.CaseId);
        builder.HasIndex(c => c.ChangedOn);
    }
}

internal sealed class ExternalCaseJsonConfiguration : IEntityTypeConfiguration<ExternalCaseJson>
{
    public void Configure(EntityTypeBuilder<ExternalCaseJson> builder)
    {
        builder.HasKey(c => new { c.ProfileId, c.CaseId });
        builder.Property(c => c.ProfileId).HasMaxLength(50);
        builder.Property(c => c.Sha256).HasMaxLength(64);
        builder.Property(c => c.SyncError).HasMaxLength(200);
        builder.HasIndex(c => c.CaseId);
    }
}
