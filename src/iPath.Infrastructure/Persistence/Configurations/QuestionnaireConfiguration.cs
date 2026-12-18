using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class QuestionnaireConfiguration : IEntityTypeConfiguration<Questionnaire>
{
    public void Configure(EntityTypeBuilder<Questionnaire> builder)
    {
        builder.HasKey(q => q.Id);
        builder.Property(q => q.Id).ValueGeneratedNever();
        builder.Property(q => q.FhirId).HasMaxLength(Questionnaire.FhirIdMaxLength).IsRequired();
        builder.HasIndex(q => q.FhirId).IsUnique();
        builder.Property(q => q.Name).HasMaxLength(Questionnaire.NameMaxLength).IsRequired();
        builder.Property(q => q.Usage).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property<string>("AlsoUsagesText").HasMaxLength(60).IsRequired().HasDefaultValue(string.Empty);
        builder.Ignore(q => q.AlsoUsages);
        builder.ComplexProperty(q => q.Settings, pb =>
        {
            pb.ToJson();
            pb.Property(x => x.TextMode).HasConversion<string>();
            pb.ComplexCollection(x => x.Templates);
        });
        builder.Ignore(q => q.SortOrder);
        builder.Property(q => q.Revision).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(q => q.DomainEvents);
    }
}

internal sealed class QuestionnaireVersionConfiguration : IEntityTypeConfiguration<QuestionnaireVersion>
{
    public void Configure(EntityTypeBuilder<QuestionnaireVersion> builder)
    {
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).ValueGeneratedNever();
        builder.Property(v => v.Json).IsRequired();
        builder.Property(v => v.FileName).HasMaxLength(QuestionnaireVersion.FileNameMaxLength);
        builder.Property(v => v.Status).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.HasIndex(v => new { v.QuestionnaireId, v.Number }).IsUnique();

        // Exactly one active version per questionnaire, also against two concurrent uploads.
        builder.HasIndex(v => v.QuestionnaireId)
            .IsUnique()
            .HasFilter("Status = 'Active'")
            .HasDatabaseName("IX_QuestionnaireVersions_OneActive");

        builder.HasOne<Questionnaire>().WithMany().HasForeignKey(v => v.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(v => v.DomainEvents);
    }
}

internal sealed class CommunityQuestionnaireLinkConfiguration : IEntityTypeConfiguration<CommunityQuestionnaireLink>
{
    public void Configure(EntityTypeBuilder<CommunityQuestionnaireLink> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Usage).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.HasIndex(l => new { l.CommunityId, l.QuestionnaireId, l.Usage }).IsUnique();
        builder.HasIndex(l => new { l.CommunityId, l.Usage });

        // QCOMM1: the community's own text; null columns are the global setting (rows saved before QCOMM1 read as null).
        builder.Property(l => l.TextMode).HasConversion<string>().HasMaxLength(20);
        builder.Property<string?>("TemplatesJson");
        builder.Ignore(l => l.Templates);
        builder.Ignore(l => l.Text);
        builder.HasIndex(l => l.QuestionnaireId);
        builder.HasOne<Community>().WithMany().HasForeignKey(l => l.CommunityId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Questionnaire>().WithMany().HasForeignKey(l => l.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(l => l.DomainEvents);
    }
}

internal sealed class GroupQuestionnaireLinkConfiguration : IEntityTypeConfiguration<GroupQuestionnaireLink>
{
    public void Configure(EntityTypeBuilder<GroupQuestionnaireLink> builder)
    {
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Usage).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.HasIndex(l => new { l.GroupId, l.QuestionnaireId, l.Usage }).IsUnique();
        builder.HasIndex(l => new { l.GroupId, l.Usage });
        builder.HasIndex(l => l.QuestionnaireId);
        builder.HasOne<Group>().WithMany().HasForeignKey(l => l.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Questionnaire>().WithMany().HasForeignKey(l => l.QuestionnaireId).OnDelete(DeleteBehavior.Restrict);
        builder.ConfigureAuditFields();
        builder.Ignore(l => l.DomainEvents);
    }
}
