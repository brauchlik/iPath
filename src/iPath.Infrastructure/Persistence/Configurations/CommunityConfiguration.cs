using iPath.Application.Accounts;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class CommunityConfiguration : IEntityTypeConfiguration<Community>
{
    public void Configure(EntityTypeBuilder<Community> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Name).HasMaxLength(Community.NameMaxLength).IsRequired();
        builder.Property(c => c.NormalizedName).HasMaxLength(Community.NameMaxLength).IsRequired();
        builder.HasIndex(c => c.NormalizedName).IsUnique();
        builder.Ignore(c => c.Description);

        // Stored lower-case (Community.NormalizeSlug), so this index makes the slug unique in every spelling.
        builder.Property(c => c.Slug).HasMaxLength(Community.SlugMaxLength).IsRequired();
        builder.HasIndex(c => c.Slug).IsUnique();
        builder.Ignore(c => c.PortalText);
        builder.Ignore(c => c.AcceptsRegistrations);
        builder.Ignore(c => c.ApplicationAlertAddress);
        builder.Ignore(c => c.FoldersAllowed);
        builder.ComplexProperty(c => c.Settings, pb => pb.ToJson());
        builder.Ignore(c => c.GeneralFormQuestionnaireId);
        builder.Property(c => c.Version).IsConcurrencyToken();
        builder.HasIndex(c => c.LegacyId).IsUnique();
        builder.Ignore(c => c.ChangedSinceImport);
        builder.ConfigureAuditFields();
        builder.Ignore(c => c.DomainEvents);
    }
}

internal sealed class CommunityMembershipConfiguration : IEntityTypeConfiguration<CommunityMembership>
{
    public void Configure(EntityTypeBuilder<CommunityMembership> builder)
    {
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(m => m.BanReason).HasMaxLength(CommunityMembership.BanReasonMaxLength);
        builder.HasIndex(m => new { m.CommunityId, m.UserId }).IsUnique();
        builder.HasIndex(m => m.UserId);
        builder.HasOne<Community>().WithMany().HasForeignKey(m => m.CommunityId).OnDelete(DeleteBehavior.Cascade);

        // The import deletes replaceable accounts in bulk; an account with a membership is kept (it was changed by an
        // admin), so this cascade is a safety net, not a path that runs.
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        // Concurrency token: a Save that read the row before another Save changed or deleted it fails instead of overwriting (two pages, two gates).
        builder.Property(m => m.ModifiedOn).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(m => m.DomainEvents);
    }
}

internal sealed class TermsVersionConfiguration : IEntityTypeConfiguration<TermsVersion>
{
    public void Configure(EntityTypeBuilder<TermsVersion> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.ScopeKey).HasMaxLength(TermsVersion.ScopeKeyMaxLength).IsRequired();
        builder.Property(t => t.Text).IsRequired();
        builder.HasIndex(t => new { t.ScopeKey, t.Version }).IsUnique();
        builder.HasOne<Community>().WithMany().HasForeignKey(t => t.CommunityId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(t => t.DomainEvents);
    }
}

internal sealed class SystemSettingsConfiguration : IEntityTypeConfiguration<SystemSettings>
{
    public void Configure(EntityTypeBuilder<SystemSettings> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.HasOne<Community>().WithMany().HasForeignKey(s => s.DefaultCommunityId).OnDelete(DeleteBehavior.Restrict);
        builder.ComplexProperty(s => s.Settings, pb => pb.ToJson());
        builder.Ignore(s => s.ContactAddress);
        builder.Ignore(s => s.DraftRetentionDays);
        builder.Ignore(s => s.EventLogRetentionDays);
        builder.Ignore(s => s.ReadOnly);
        builder.Ignore(s => s.ReadOnlyMessage);
        builder.Ignore(s => s.ActiveLanguages);
        builder.Ignore(s => s.AdminSetsImportedPasswords);
        builder.Ignore(s => s.Version);

        // X12: the client's version token rides on this column.
        builder.Property(s => s.ModifiedOn).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(s => s.DomainEvents);
    }
}

internal sealed class CommunityApplicationConfiguration : IEntityTypeConfiguration<CommunityApplication>
{
    public void Configure(EntityTypeBuilder<CommunityApplication> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Message).HasMaxLength(CommunityApplication.MessageMaxLength);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        // One application per user and community; applying again reopens it. Two applications at once take turns
        // (the community's gate), and this index backs that up.
        builder.HasIndex(a => new { a.CommunityId, a.UserId }).IsUnique();
        builder.HasIndex(a => a.UserId);
        builder.HasOne<Community>().WithMany().HasForeignKey(a => a.CommunityId).OnDelete(DeleteBehavior.Cascade);

        // As for memberships: the import never replaces an account that applied (it has signed in, so it was taken
        // over or registered here), so this cascade is a safety net.
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.ConfigureAuditFields();
        builder.Ignore(a => a.DomainEvents);
    }
}

internal sealed class TermsAcceptanceConfiguration : IEntityTypeConfiguration<TermsAcceptance>
{
    public void Configure(EntityTypeBuilder<TermsAcceptance> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.HasIndex(a => new { a.UserId, a.TermsVersionId }).IsUnique();
        builder.HasOne<TermsVersion>().WithMany().HasForeignKey(a => a.TermsVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.ConfigureAuditFields();
        builder.Ignore(a => a.DomainEvents);
    }
}
