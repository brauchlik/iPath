using iPath.Domain.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class SignInFailureConfiguration : IEntityTypeConfiguration<SignInFailure>
{
    public void Configure(EntityTypeBuilder<SignInFailure> builder)
    {
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.Address).HasMaxLength(SignInFailure.AddressMaxLength).IsRequired();
        builder.Property(f => f.OccurredOn).IsRequired();
        builder.HasIndex(f => new { f.Address, f.OccurredOn });
    }
}
