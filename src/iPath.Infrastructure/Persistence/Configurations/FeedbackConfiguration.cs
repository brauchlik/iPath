using iPath.Application.Accounts;
using iPath.Domain.UserFeedback;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class FeedbackConfiguration : IEntityTypeConfiguration<Feedback>
{
    public void Configure(EntityTypeBuilder<Feedback> builder)
    {
        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id).ValueGeneratedNever();
        builder.Property(f => f.Text).HasMaxLength(Feedback.TextMaxLength).IsRequired();
        builder.Property(f => f.Context).HasMaxLength(Feedback.ContextMaxLength).IsRequired();
        builder.Property(f => f.CreatedOn).IsRequired();

        builder.HasIndex(f => f.CreatedOn);
        builder.HasOne<User>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(f => f.DomainEvents);
    }
}
