using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class PendingUploadConfiguration : IEntityTypeConfiguration<PendingUpload>
{
    public void Configure(EntityTypeBuilder<PendingUpload> builder)
    {
        builder.HasKey(p => p.ImageId);
        builder.Property(p => p.ImageId).ValueGeneratedNever();
        builder.Property(p => p.StorageProfileId).HasMaxLength(CaseImage.StorageProfileIdMaxLength).IsRequired();
        builder.Property(p => p.BlobKey).HasMaxLength(CaseImage.BlobKeyMaxLength).IsRequired();
        builder.Property(p => p.Sha256).HasMaxLength(CaseImage.ContentHashLength).IsRequired();
        builder.Property(p => p.LastError).HasMaxLength(PendingUpload.ErrorMaxLength);
        builder.HasIndex(p => new { p.StorageProfileId, p.CreatedOn });
        builder.HasIndex(p => p.NextAttemptOn);
    }
}
