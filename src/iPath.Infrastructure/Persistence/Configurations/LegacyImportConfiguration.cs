using iPath.Domain.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class LegacyImportRunConfiguration : IEntityTypeConfiguration<LegacyImportRun>
{
    public void Configure(EntityTypeBuilder<LegacyImportRun> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Phase).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(r => r.CountsJson).IsRequired();
        builder.Property(r => r.Version).IsConcurrencyToken();
        builder.HasIndex(r => r.StartedOn);
        builder.HasIndex(r => r.LegacyGroupId);
        builder.ConfigureAuditFields();
        builder.Ignore(r => r.DomainEvents);
    }
}

internal sealed class LegacyGroupImportJobConfiguration : IEntityTypeConfiguration<LegacyGroupImportJob>
{
    public void Configure(EntityTypeBuilder<LegacyGroupImportJob> builder)
    {
        builder.ConfigureJob();
        builder.HasIndex(j => j.RunId).IsUnique();
        builder.HasOne<LegacyImportRun>().WithMany().HasForeignKey(j => j.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LegacyImportLogLineConfiguration : IEntityTypeConfiguration<LegacyImportLogLine>
{
    public void Configure(EntityTypeBuilder<LegacyImportLogLine> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Text).HasMaxLength(LegacyImportLogLine.TextMaxLength).IsRequired();
        builder.HasIndex(l => new { l.RunId, l.At });
        builder.HasOne<LegacyImportRun>().WithMany().HasForeignKey(l => l.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LegacyImportReviewItemConfiguration : IEntityTypeConfiguration<LegacyImportReviewItem>
{
    public void Configure(EntityTypeBuilder<LegacyImportReviewItem> builder)
    {
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.Kind).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(i => i.Title).HasMaxLength(LegacyImportReviewItem.TitleMaxLength);
        builder.HasIndex(i => new { i.RunId, i.Kind, i.LegacyId }).IsUnique();
        builder.HasOne<LegacyImportRun>().WithMany().HasForeignKey(i => i.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class LegacyRemovalConfiguration : IEntityTypeConfiguration<LegacyRemoval>
{
    public void Configure(EntityTypeBuilder<LegacyRemoval> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.HasIndex(r => new { r.Kind, r.LegacyGroupId, r.LegacyId }).IsUnique();
        builder.ConfigureAuditFields();
        builder.Ignore(r => r.DomainEvents);
    }
}
