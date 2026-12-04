using iPath.Domain.UploadLinks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

// UPLINK1. No foreign keys, agreed with the import owner: the case and the creator are checked at use time (UploadLinkAuthenticator) and the daily cleanup
// (UploadLinkCleanup) deletes the links of a case or an account that is gone, so a missed delete can never leave a working link.
internal sealed class UploadLinkConfiguration : IEntityTypeConfiguration<UploadLink>
{
    public void Configure(EntityTypeBuilder<UploadLink> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.CaseId).IsRequired();
        builder.Property(l => l.CreatedById).IsRequired();
        builder.Property(l => l.TokenHash).HasMaxLength(UploadLink.TokenHashLength).IsRequired();
        builder.Property(l => l.DisplayPrefix).HasMaxLength(UploadLink.DisplayPrefixMaxLength).IsRequired();
        builder.Property(l => l.CreatedOn).IsRequired();
        builder.Property(l => l.ExpiresOn).IsRequired();
        builder.Property(l => l.RevokedBy).HasMaxLength(UploadLink.RevokedByMaxLength);
        builder.Property(l => l.RevokeReason).HasMaxLength(UploadLink.RevokeReasonMaxLength);

        // Every link request looks the ticket up by its hash.
        builder.HasIndex(l => l.TokenHash).IsUnique();
        builder.HasIndex(l => l.CaseId);
        builder.HasIndex(l => l.CreatedById);
        builder.Ignore(l => l.DomainEvents);
    }
}
