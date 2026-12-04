using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal static class AuditFieldsConfiguration
{
    public const int UserIdMaxLength = 100;

    public static void ConfigureAuditFields<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class, IAuditable
    {
        builder.Property(e => e.CreatedOn).IsRequired();
        builder.Property(e => e.CreatedBy).HasMaxLength(UserIdMaxLength).IsRequired();
        builder.Property(e => e.ModifiedOn).IsRequired();
        builder.Property(e => e.ModifiedBy).HasMaxLength(UserIdMaxLength).IsRequired();
    }
}
