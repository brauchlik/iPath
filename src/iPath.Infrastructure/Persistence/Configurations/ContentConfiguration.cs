using iPath.Application.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

internal sealed class NewsConfiguration : IEntityTypeConfiguration<News>
{
    public void Configure(EntityTypeBuilder<News> builder)
    {
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).ValueGeneratedNever();
        builder.Property(n => n.Title).HasMaxLength(News.TitleMaxLength).IsRequired();
        builder.Property(n => n.Body).IsRequired();
        builder.Property(n => n.Audience).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.HasIndex(n => new { n.Pinned, n.PublishedOn });
        builder.HasOne<Community>().WithMany().HasForeignKey(n => n.CommunityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(n => n.AuthorId).OnDelete(DeleteBehavior.SetNull);
        builder.Ignore(n => n.Version);

        // X12: the client's version token rides on this column.
        builder.Property(n => n.ModifiedOn).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(n => n.DomainEvents);
    }
}

internal sealed class PageConfiguration : IEntityTypeConfiguration<Page>
{
    public void Configure(EntityTypeBuilder<Page> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        // Stored lower-case (Page.Normalize), so this index makes the name unique in every spelling on both providers.
        builder.Property(p => p.Name).HasMaxLength(Page.NameMaxLength).IsRequired();
        builder.HasIndex(p => p.Name).IsUnique();
        builder.Property(p => p.Title).HasMaxLength(Page.TitleMaxLength).IsRequired();
        builder.Property(p => p.Body).IsRequired();
        builder.Ignore(p => p.Version);
        builder.Property(p => p.ModifiedOn).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(p => p.DomainEvents);
    }
}
