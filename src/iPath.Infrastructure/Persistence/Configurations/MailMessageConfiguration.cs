using iPath.Domain.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class MailMessageConfiguration : IEntityTypeConfiguration<MailMessage>
{
    public void Configure(EntityTypeBuilder<MailMessage> builder)
    {
        builder.ConfigureJob();
        builder.Property(m => m.TemplateName).HasMaxLength(MailMessage.TemplateNameMaxLength).IsRequired();
        builder.Property(m => m.Language).HasMaxLength(MailMessage.LanguageMaxLength).IsRequired();
        builder.Property(m => m.Recipient).HasMaxLength(MailMessage.RecipientMaxLength).IsRequired();
        builder.Property(m => m.Model).IsRequired();
        builder.Property(m => m.Subject).HasMaxLength(MailMessage.SubjectMaxLength);
        builder.HasIndex(m => m.CreatedOn);
    }
}
