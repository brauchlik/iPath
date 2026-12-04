using iPath.Application.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class GroupConfiguration : IEntityTypeConfiguration<Group>
{
    public void Configure(EntityTypeBuilder<Group> builder)
    {
        builder.HasKey(g => g.Id);
        builder.Property(g => g.Id).ValueGeneratedNever();
        builder.Property(g => g.Name).HasMaxLength(Group.NameMaxLength).IsRequired();
        builder.Property(g => g.NormalizedName).HasMaxLength(Group.NameMaxLength).IsRequired();
        builder.HasIndex(g => new { g.CommunityId, g.NormalizedName }).IsUnique();
        builder.Property(g => g.MembershipMode).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.ComplexProperty(g => g.Settings, pb =>
        {
            pb.ToJson();
            pb.Property(x => x.BlindOpinions).HasConversion<string>();
        });
        builder.Ignore(g => g.Description);
        builder.Ignore(g => g.BlindOpinions);
        builder.Ignore(g => g.CaseTemplate);
        builder.Ignore(g => g.CaseTypes);
        builder.Property(g => g.Version).IsConcurrencyToken();
        builder.HasIndex(g => g.LegacyId).IsUnique();
        builder.Ignore(g => g.ChangedSinceImport);

        // A community with groups is not deleted (there is no such command); the cases would go with it.
        builder.HasOne<Community>().WithMany().HasForeignKey(g => g.CommunityId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(g => g.DomainEvents);
    }
}

internal sealed class GroupMemberConfiguration : IEntityTypeConfiguration<GroupMember>
{
    public void Configure(EntityTypeBuilder<GroupMember> builder)
    {
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();

        // Changes to one group's members take turns (the gate), and this index backs that up.
        builder.HasIndex(m => new { m.GroupId, m.UserId }).IsUnique();
        builder.HasIndex(m => m.UserId);
        builder.Property(m => m.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(m => m.BanReason).HasMaxLength(GroupMember.BanReasonMaxLength);
        builder.HasOne<Group>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        // Concurrency token: a Save that read the row before another Save changed or deleted it fails instead of overwriting (two pages, two gates).
        builder.Property(m => m.ModifiedOn).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(m => m.DomainEvents);
    }
}

internal sealed class GroupCommunityLinkConfiguration : IEntityTypeConfiguration<GroupCommunityLink>
{
    public void Configure(EntityTypeBuilder<GroupCommunityLink> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.HasIndex(l => new { l.GroupId, l.CommunityId }).IsUnique();
        builder.HasOne<Group>().WithMany().HasForeignKey(l => l.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Community>().WithMany().HasForeignKey(l => l.CommunityId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(l => l.DomainEvents);
    }
}
