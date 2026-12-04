using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class UserTwoFactorConfiguration : IEntityTypeConfiguration<UserTwoFactor>
{
    public void Configure(EntityTypeBuilder<UserTwoFactor> builder)
    {
        // One row per account: the key is the account's id.
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.ProtectedSecret).HasMaxLength(UserTwoFactor.SecretMaxLength);
        builder.Property(t => t.PendingSecret).HasMaxLength(UserTwoFactor.SecretMaxLength);
        builder.Property(t => t.RecoveryCodeHashes).HasMaxLength(UserTwoFactor.RecoveryHashesMaxLength).IsRequired();
        builder.Ignore(t => t.IsEnabled);
        builder.Ignore(t => t.RecoveryCodesLeft);
        builder.HasOne<User>().WithOne().HasForeignKey<UserTwoFactor>(t => t.Id).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(t => t.DomainEvents);
    }
}
