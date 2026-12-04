using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.TaskAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class TaskAssignmentConfiguration : IEntityTypeConfiguration<TaskAssignment>
{
    public void Configure(EntityTypeBuilder<TaskAssignment> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.Type).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(t => t.Mode).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(t => t.State).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(t => t.Note).HasMaxLength(TaskAssignment.TextMaxLength);
        builder.Property(t => t.Reason).HasMaxLength(TaskAssignment.TextMaxLength);
        builder.Property(t => t.Version).IsConcurrencyToken();
        builder.Ignore(t => t.IsOpen);

        // At most one open task (Proposed or Accepted) of one type per case: the database holds the line the handlers check first.
        builder.HasIndex(t => new { t.CaseId, t.Type })
            .IsUnique()
            .HasFilter("State IN ('Proposed', 'Accepted')")
            .HasDatabaseName("ix_task_assignments_one_open_per_case_and_type");

        // My tasks (by state) and the case's tasks.
        builder.HasIndex(t => new { t.AssigneeId, t.State });
        builder.HasIndex(t => t.CaseId);

        // A deleted case or assignee takes the task along; a person who only assigned or closed one is dropped from it, the task stays.
        builder.HasOne<Case>().WithMany().HasForeignKey(t => t.CaseId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.AssigneeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.AssignerId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(t => t.ClosedById).OnDelete(DeleteBehavior.SetNull);
        builder.Ignore(t => t.DomainEvents);
    }
}
