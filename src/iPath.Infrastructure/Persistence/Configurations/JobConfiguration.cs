using iPath.Domain.Jobs;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal static class JobConfiguration
{
    public static void ConfigureJob<TJob>(this EntityTypeBuilder<TJob> builder)
        where TJob : Job
    {
        builder.HasKey(j => j.Id);
        builder.Property(j => j.Id).ValueGeneratedNever();
        builder.Property(j => j.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(j => j.NextAttemptOn).IsRequired();
        builder.Property(j => j.LastError).HasMaxLength(Job.LastErrorMaxLength);
        builder.Property(j => j.Version).IsConcurrencyToken();
        builder.HasIndex(j => new { j.Status, j.NextAttemptOn });
        builder.HasIndex(j => new { j.Status, j.FinishedOn });
        builder.ConfigureAuditFields();
        builder.Ignore(j => j.DomainEvents);
    }
}
