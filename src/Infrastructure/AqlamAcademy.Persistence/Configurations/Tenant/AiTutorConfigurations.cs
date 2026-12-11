using AqlamAcademy.Domain.Learning;
using AqlamAcademy.Infrastructure.Persistence.Constants;
using Finbuckle.MultiTenant.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AqlamAcademy.Infrastructure.Persistence.Configurations.Tenant;

public class CourseAiSettingsConfiguration : IEntityTypeConfiguration<CourseAiSettings>
{
    public void Configure(EntityTypeBuilder<CourseAiSettings> builder)
    {
        builder.ToTable("CourseAiSettings", SchemaNames.Learning);
        builder.IsMultiTenant();
        builder.Property<string>("TenantId").HasMaxLength(64);
        builder.HasIndex("TenantId");

        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.CourseId).IsUnique();
        builder.Property(x => x.CustomPrompt).HasMaxLength(CourseAiSettings.MaxCustomPromptLength);
        builder.Property(x => x.WelcomeMessage).HasMaxLength(CourseAiSettings.MaxWelcomeLength);
    }
}

public class AiQueryConfiguration : IEntityTypeConfiguration<AiQuery>
{
    public void Configure(EntityTypeBuilder<AiQuery> builder)
    {
        builder.ToTable("AiQueries", SchemaNames.Learning);
        builder.IsMultiTenant();
        builder.Property<string>("TenantId").HasMaxLength(64);
        builder.HasIndex("TenantId");

        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.UserId, x.CourseId, x.CreatedAtUtc });
        builder.Property(x => x.Question).IsRequired().HasMaxLength(600);
        builder.Property(x => x.Answer).IsRequired().HasMaxLength(6000);
        builder.Property(x => x.SourcesJson).IsRequired().HasMaxLength(4000);
        builder.Property(x => x.Provider).IsRequired().HasMaxLength(100);
    }
}
