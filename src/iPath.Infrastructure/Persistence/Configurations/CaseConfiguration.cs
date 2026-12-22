using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class CaseConfiguration : IEntityTypeConfiguration<Case>
{
    public void Configure(EntityTypeBuilder<Case> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Title).HasMaxLength(Case.TitleMaxLength).IsRequired();
        builder.ComplexProperty(c => c.Content, pb =>
        {
            pb.ToJson();
            pb.Property(x => x.DescriptionFormat).HasConversion<string>();
        });
        builder.Ignore(c => c.AccessionNo);
        builder.Ignore(c => c.Subtitle);
        builder.Ignore(c => c.Description);
        builder.Ignore(c => c.LegacyDescriptionHtml);
        builder.Ignore(c => c.DescriptionFormat);
        builder.Ignore(c => c.CaseType);
        builder.Ignore(c => c.BodySiteCode);
        builder.Ignore(c => c.BodySiteQualifiers);
        builder.Ignore(c => c.LegacyType);
        builder.Property(c => c.State).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.RemovalReason).HasMaxLength(Case.RemovalReasonMaxLength);
        builder.Property(c => c.EnteredOn).IsRequired();
        builder.HasIndex(c => c.LegacyId).IsUnique();
        builder.Ignore(c => c.ChangedSinceImport);
        builder.Ignore(c => c.HasTitle);
        builder.Ignore(c => c.IsTrashed);
        builder.Property(c => c.Version).IsConcurrencyToken();
        builder.HasIndex(c => new { c.State, c.TrashedOn });

        // The group list: newest first.
        builder.HasIndex(c => new { c.GroupId, c.EnteredOn });
        builder.HasIndex(c => c.OwnerId);
        builder.HasOne<Group>().WithMany().HasForeignKey(c => c.GroupId).OnDelete(DeleteBehavior.Restrict);

        // An account that owns cases is never deleted with them.
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.OwnerId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(c => c.DomainEvents);
    }
}

internal sealed class CaseImageConfiguration : IEntityTypeConfiguration<CaseImage>
{
    public void Configure(EntityTypeBuilder<CaseImage> builder)
    {
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.OriginalFileName).HasMaxLength(CaseImage.OriginalFileNameMaxLength).IsRequired();
        builder.Property(i => i.ContentType).HasMaxLength(CaseImage.ContentTypeMaxLength).IsRequired();
        builder.Property(i => i.BlobKey).HasMaxLength(CaseImage.BlobKeyMaxLength).IsRequired();
        builder.Property(i => i.ContentHash).HasMaxLength(CaseImage.ContentHashLength);
        builder.Ignore(i => i.HasOriginal);
        builder.Ignore(i => i.HasServableOriginal);
        builder.Property(i => i.ImportStatus).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(i => i.ImportStatus);
        builder.Property(i => i.StorageProfileId).HasMaxLength(CaseImage.StorageProfileIdMaxLength).IsRequired();
        builder.HasIndex(i => i.BlobKey).IsUnique();
        builder.HasIndex(i => i.CaseId);
        builder.HasOne<Case>().WithMany().HasForeignKey(i => i.CaseId).OnDelete(DeleteBehavior.Cascade);

        // The file of an Image document: the same id.
        builder.HasOne<CaseDocument>().WithOne().HasForeignKey<CaseImage>(i => i.Id).OnDelete(DeleteBehavior.Cascade);
        builder.ConfigureAuditFields();
        builder.Ignore(i => i.DomainEvents);
    }
}

internal sealed class CommentConfiguration : IEntityTypeConfiguration<Comment>
{
    public void Configure(EntityTypeBuilder<Comment> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Text).HasMaxLength(Comment.TextMaxLength).IsRequired();
        builder.Property(c => c.PostedOn).IsRequired();
        builder.Property(c => c.EditableUntil).IsRequired();

        // CGRACE1: the marker is the guard of the one notification (a concurrency token), and the job's query (not yet notified, grace time over) is an index range.
        builder.Property(c => c.NotifiedOn).IsConcurrencyToken();
        builder.HasIndex(c => new { c.NotifiedOn, c.EditableUntil });
        builder.Property(c => c.LegacyType).HasMaxLength(Comment.LegacyTypeMaxLength);
        builder.Property(c => c.Type).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.MorphologyCode).HasMaxLength(8);
        builder.ComplexProperty(c => c.View, pb => pb.ToJson());
        builder.Property(c => c.RemovedBy).HasConversion<string>().HasMaxLength(20);
        builder.Ignore(c => c.IsRemoved);
        builder.HasIndex(c => c.LegacyId).IsUnique();
        builder.Ignore(c => c.ChangedSinceImport);
        builder.HasIndex(c => new { c.CaseId, c.PostedOn });
        builder.HasOne<Case>().WithMany().HasForeignKey(c => c.CaseId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.Restrict);

        // A document removed (by the import, later by a user) leaves its comments on the case.
        builder.HasIndex(c => c.DocumentId);
        builder.HasOne<CaseDocument>().WithMany().HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.SetNull);
        builder.ConfigureAuditFields();
        builder.Ignore(c => c.DomainEvents);
    }
}

internal sealed class CommentResponseConfiguration : IEntityTypeConfiguration<CommentResponse>
{
    public void Configure(EntityTypeBuilder<CommentResponse> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Json).IsRequired();
        // One response per comment: every read assumes it, so the database enforces it.
        builder.HasIndex(r => r.CommentId).IsUnique();
        builder.HasIndex(r => r.QuestionnaireId);
        builder.HasIndex(r => r.VersionId);
        builder.HasOne<Comment>().WithMany().HasForeignKey(r => r.CommentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Questionnaire>().WithMany().HasForeignKey(r => r.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<QuestionnaireVersion>().WithMany().HasForeignKey(r => r.VersionId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(r => r.DomainEvents);
    }
}

internal sealed class QuestionnaireResponseConfiguration : IEntityTypeConfiguration<QuestionnaireResponse>
{
    public void Configure(EntityTypeBuilder<QuestionnaireResponse> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Json).IsRequired();

        // Keyed by case and questionnaire: a second form next to the General form needs no migration.
        builder.HasIndex(r => new { r.CaseId, r.QuestionnaireId }).IsUnique();
        builder.HasIndex(r => r.VersionId);
        builder.HasOne<Case>().WithMany().HasForeignKey(r => r.CaseId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Questionnaire>().WithMany().HasForeignKey(r => r.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<QuestionnaireVersion>().WithMany().HasForeignKey(r => r.VersionId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(r => r.DomainEvents);
    }
}

internal sealed class CaseVisitConfiguration : IEntityTypeConfiguration<CaseVisit>
{
    public void Configure(EntityTypeBuilder<CaseVisit> builder)
    {
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.LastVisitedOn).IsRequired();
        builder.HasIndex(v => new { v.UserId, v.CaseId }).IsUnique();
        builder.HasIndex(v => v.CaseId);
        builder.HasOne<Case>().WithMany().HasForeignKey(v => v.CaseId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.ConfigureAuditFields();
        builder.Ignore(v => v.DomainEvents);
    }
}

internal sealed class CaseDocumentVisitConfiguration : IEntityTypeConfiguration<CaseDocumentVisit>
{
    public void Configure(EntityTypeBuilder<CaseDocumentVisit> builder)
    {
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.LastVisitedOn).IsRequired();
        builder.HasIndex(v => new { v.UserId, v.DocumentId }).IsUnique();
        builder.HasIndex(v => v.DocumentId);
        builder.HasOne<CaseDocument>().WithMany().HasForeignKey(v => v.DocumentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(v => v.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.ConfigureAuditFields();
        builder.Ignore(v => v.DomainEvents);
    }
}

internal sealed class CaseDocumentConfiguration : IEntityTypeConfiguration<CaseDocument>
{
    public void Configure(EntityTypeBuilder<CaseDocument> builder)
    {
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.ComplexProperty(d => d.Metadata, pb => pb.ToJson());
        builder.Ignore(d => d.Title);
        builder.Ignore(d => d.Description);
        builder.Ignore(d => d.Stain);
        builder.Ignore(d => d.Url);
        builder.Ignore(d => d.Host);
        builder.Ignore(d => d.Magnification);
        builder.HasIndex(d => new { d.CaseId, d.ParentId, d.SortOrder });
        builder.HasIndex(d => d.LegacyId).IsUnique();
        builder.HasOne<Case>().WithMany().HasForeignKey(d => d.CaseId).OnDelete(DeleteBehavior.Cascade);

        // Restrict: a folder is removed only once it is empty, so no document goes with it unseen. A choice, not a
        // provider limit: the "second cascade path" rule is SQL Server's, and Sqlite and Postgres would allow a cascade.
        builder.HasOne<CaseDocument>().WithMany().HasForeignKey(d => d.ParentId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(d => d.DomainEvents);
    }
}
