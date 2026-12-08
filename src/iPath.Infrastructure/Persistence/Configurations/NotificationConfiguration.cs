using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).ValueGeneratedNever();
        builder.Property(n => n.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(n => n.Subject).HasMaxLength(Notification.SubjectMaxLength).IsRequired();
        builder.Property(n => n.CreatedOn).IsRequired();

        // The bell's list and unread count: the owner's rows, newest first.
        builder.HasIndex(n => new { n.OwnerId, n.CreatedOn });
        builder.HasIndex(n => n.CaseId);

        // A deleted account or case takes its notifications along (cases are deleted only as drafts, which no notification names).
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.OwnerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Case>().WithMany().HasForeignKey(n => n.CaseId).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(n => n.DomainEvents);
    }
}

internal sealed class GroupSubscriptionConfiguration : IEntityTypeConfiguration<GroupSubscription>
{
    public void Configure(EntityTypeBuilder<GroupSubscription> builder)
    {
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Sources).HasConversion<int>();

        // NOTIF2: FilterCodes holds both filters; these two are views of it.
        builder.Ignore(s => s.BodySiteCodes);
        builder.Ignore(s => s.CaseTypeCodes);
        builder.HasIndex(s => new { s.UserId, s.GroupId }).IsUnique();

        // The case events read a group's rows at once.
        builder.HasIndex(s => s.GroupId);

        // A deleted account or group takes its subscriptions along.
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Group>().WithMany().HasForeignKey(s => s.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.ConfigureAuditFields();
        builder.Ignore(s => s.DomainEvents);
    }
}
