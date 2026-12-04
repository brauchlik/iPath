using iPath.Domain.ApiTokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class ApiTokenUsageDayConfiguration : IEntityTypeConfiguration<ApiTokenUsageDay>
{
    public void Configure(EntityTypeBuilder<ApiTokenUsageDay> builder)
    {
        // Unique on token and day: the key. The day index serves the cleanup and the period filter.
        builder.HasKey(u => new { u.TokenId, u.Day });
        builder.HasIndex(u => u.Day);
        builder.HasOne<ApiToken>().WithMany().HasForeignKey(u => u.TokenId).OnDelete(DeleteBehavior.Cascade);
    }
}
