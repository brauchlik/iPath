using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace iPath.Infrastructure.Persistence.Configurations;

// Adjusts the model Identity builds (IdentityDbContext.OnModelCreating runs first). Applied by AppDbContext before the
// other configurations, principals before dependents, so every foreign key is named after the final table names.
internal static class IdentityModel
{
    // Fixed ids and stamps, so the seed is the same in every migration and database.
    private static readonly IdentityRole<Guid>[] RoleSeed =
    [
        Role(new Guid("0199a9c0-0000-7000-8000-000000000001"), Roles.User),
        Role(new Guid("0199a9c0-0000-7000-8000-000000000002"), Roles.Admin),
        Role(new Guid("0199a9c0-0000-7000-8000-000000000003"), Roles.Developer),
        Role(new Guid("0199a9c0-0000-7000-8000-000000000004"), Roles.QuestionnaireAdmin),
    ];

    public static void Configure(ModelBuilder modelBuilder, bool snakeCase)
    {
        modelBuilder.Entity<User>(b =>
        {
            b.Named("Users", snakeCase);
            b.Property(u => u.Id).ValueGeneratedNever();
            b.Property(u => u.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            b.Property(u => u.BanReason).HasMaxLength(User.BanReasonMaxLength);
            b.Property(u => u.LegacyPasswordHash).HasMaxLength(User.LegacyPasswordHashMaxLength);
            b.Ignore(u => u.AwaitsTakeover);
            b.Property(u => u.AlertsSuspendedOn);
            b.Property(u => u.DigestSentOn);
            b.Property(u => u.DigestNudgedCount);
            b.Ignore(u => u.IsLockedByAdmin);

            // Identity's own email index is not unique; "the email stays taken" needs the database to say so too,
            // because two registrations can pass UserManager's check at the same time.
            b.HasIndex(u => u.NormalizedEmail).IsUnique();
            b.ConfigureAuditFields();
            b.Ignore(u => u.DomainEvents);
        });
        modelBuilder.Entity<IdentityRole<Guid>>(b =>
        {
            b.Named("Roles", snakeCase);
            b.HasData(RoleSeed);
        });
        modelBuilder.Entity<IdentityUserRole<Guid>>(b => b.Named("UserRoles", snakeCase));
        modelBuilder.Entity<IdentityUserClaim<Guid>>(b => b.Named("UserClaims", snakeCase));
        modelBuilder.Entity<IdentityUserLogin<Guid>>(b => b.Named("UserLogins", snakeCase));
        modelBuilder.Entity<IdentityUserToken<Guid>>(b => b.Named("UserTokens", snakeCase));
        modelBuilder.Entity<IdentityRoleClaim<Guid>>(b => b.Named("RoleClaims", snakeCase));
    }

    // Identity names its tables ("AspNetUsers", ...) and indexes explicitly, and the Postgres naming convention leaves
    // explicit names alone; so they are named here, in each provider's style.
    private static void Named<TEntity>(this EntityTypeBuilder<TEntity> builder, string table, bool snakeCase)
        where TEntity : class
    {
        var tableName = snakeCase ? SnakeCase(table) : table;
        builder.ToTable(tableName);
        foreach (var index in builder.Metadata.GetDeclaredIndexes())
        {
            index.SetDatabaseName(snakeCase
                ? $"ix_{tableName}_{string.Join("_", index.Properties.Select(p => SnakeCase(p.Name)))}"
                : null);
        }
    }

    private static string SnakeCase(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));

    private static IdentityRole<Guid> Role(Guid id, string name) => new()
    {
        Id = id,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        ConcurrencyStamp = id.ToString(),
    };
}

internal sealed class UserProfileConfiguration : IEntityTypeConfiguration<UserProfile>
{
    public void Configure(EntityTypeBuilder<UserProfile> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.HasOne<User>().WithOne().HasForeignKey<UserProfile>(p => p.Id).OnDelete(DeleteBehavior.Cascade);
        builder.ComplexProperty(p => p.Data, pb => pb.ToJson());
        builder.Ignore(p => p.FirstName);
        builder.Ignore(p => p.FamilyName);
        builder.Ignore(p => p.Initials);
        builder.Ignore(p => p.Specialisation);
        builder.Ignore(p => p.Organisation);
        builder.Ignore(p => p.Phone);
        builder.Ignore(p => p.Street);
        builder.Ignore(p => p.PostalCode);
        builder.Ignore(p => p.City);
        builder.Ignore(p => p.Country);
        builder.Ignore(p => p.Title);
        builder.Ignore(p => p.IsConsultant);
        builder.Ignore(p => p.Version);

        // X12: the client's version token rides on this column; two saves from the same state: the second fails instead of overwriting.
        builder.Property(p => p.ModifiedOn).IsConcurrencyToken();
        builder.ConfigureAuditFields();
        builder.Ignore(p => p.DomainEvents);
    }
}
