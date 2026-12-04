using iPath.Application.Accounts;
using iPath.Domain.ApiTokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class ApiTokenConfiguration : IEntityTypeConfiguration<ApiToken>
{
    public void Configure(EntityTypeBuilder<ApiToken> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Name).HasMaxLength(ApiToken.NameMaxLength).IsRequired();
        builder.Property(t => t.TokenHash).HasMaxLength(ApiToken.TokenHashLength).IsRequired();
        builder.Property(t => t.DisplayPrefix).HasMaxLength(ApiToken.DisplayPrefixMaxLength).IsRequired();
        builder.Property(t => t.Scopes).HasMaxLength(ApiToken.ScopesMaxLength).IsRequired();
        builder.Property(t => t.CreatedOn).IsRequired();
        builder.Property(t => t.RevokedBy).HasMaxLength(ApiToken.RevokedByMaxLength);
        builder.Property(t => t.RevokeReason).HasMaxLength(ApiToken.RevokeReasonMaxLength);
        builder.Ignore(t => t.ScopeList);

        // The sign-in of every token request looks the token up by its hash.
        builder.HasIndex(t => t.TokenHash).IsUnique();
        builder.HasIndex(t => t.AccountId);
        builder.HasIndex(t => t.CreatedById);

        // A deleted account takes its tokens along, whether it is the account the token acts as or the admin who made it.
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.CreatedById).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(t => t.DomainEvents);
    }
}
