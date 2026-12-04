using iPath.Application.Accounts;
using iPath.Domain.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> builder)
    {
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Name).HasMaxLength(Device.NameMaxLength).IsRequired();
        builder.Property(d => d.TokenHash).HasMaxLength(Device.TokenHashLength).IsRequired();
        builder.Property(d => d.PairedOn).IsRequired();

        // PUSH1: nullable, no backfill; the import never writes it.
        builder.Property(d => d.PushToken).HasMaxLength(Device.PushTokenMaxLength);

        // The sign-in of every bearer request looks the token up by its hash.
        builder.HasIndex(d => d.TokenHash).IsUnique();
        builder.HasIndex(d => d.AccountId);

        // A deleted account takes its devices along.
        builder.HasOne<User>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(d => d.DomainEvents);
    }
}
