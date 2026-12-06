using iPath.Domain.ErrorLog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class ErrorLogEntryConfiguration : IEntityTypeConfiguration<ErrorLogEntry>
{
    public void Configure(EntityTypeBuilder<ErrorLogEntry> builder)
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.OccurredOn).IsRequired();
        builder.Property(e => e.Level).HasMaxLength(ErrorLogEntry.LevelMaxLength).IsRequired();
        builder.Property(e => e.Message).HasMaxLength(ErrorLogEntry.MessageMaxLength).IsRequired();
        builder.Property(e => e.ExceptionType).HasMaxLength(ErrorLogEntry.ExceptionTypeMaxLength);
        builder.Property(e => e.StackTrace).HasMaxLength(ErrorLogEntry.StackTraceMaxLength);
        builder.Property(e => e.RequestMethod).HasMaxLength(ErrorLogEntry.RequestMethodMaxLength);
        builder.Property(e => e.RequestPath).HasMaxLength(ErrorLogEntry.RequestPathMaxLength);
        builder.Property(e => e.TraceId).HasMaxLength(ErrorLogEntry.TraceIdMaxLength);
        builder.Property(e => e.AppVersion).HasMaxLength(ErrorLogEntry.AppVersionMaxLength);

        // No foreign key on UserId: an erased account is cleared by the daily cleanup (ErrorLogRetentionCleanup).
        builder.HasIndex(e => e.OccurredOn);
    }
}
