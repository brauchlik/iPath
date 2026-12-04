using iPath.Domain.EmailImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class EmailImportLogConfiguration : IEntityTypeConfiguration<EmailImportLog>
{
    public void Configure(EntityTypeBuilder<EmailImportLog> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.MailboxId).HasMaxLength(EmailImportLog.MailboxIdMaxLength).IsRequired();
        builder.Property(l => l.MessageKey).HasMaxLength(EmailImportLog.MessageKeyLength).IsRequired();
        builder.Property(l => l.Sender).HasMaxLength(iPath.Domain.Common.EmailAddress.MaxLength);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(l => l.Reason).HasMaxLength(EmailImportLog.ReasonMaxLength);

        // One row per message of a mailbox: a second import of the same Message-ID, also after a restart, finds this one.
        builder.HasIndex(l => new { l.MailboxId, l.MessageKey }).IsUnique();
        builder.HasIndex(l => l.CreatedOn);
        builder.HasIndex(l => new { l.MailboxId, l.Status });
    }
}
