using AqlamAcademy.Domain.Courses;
using AqlamAcademy.Infrastructure.Persistence.Constants;
using Finbuckle.MultiTenant.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AqlamAcademy.Infrastructure.Persistence.Configurations.Tenant;

public class VideoAssetConfiguration : IEntityTypeConfiguration<VideoAsset>
{
    public void Configure(EntityTypeBuilder<VideoAsset> builder)
    {
        builder.ToTable("VideoAssets", SchemaNames.Courses);
        builder.IsMultiTenant();
        builder.Property<string>("TenantId").HasMaxLength(64);
        builder.HasIndex("TenantId");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.FileName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.ContentType).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Kind).HasConversion<int>().HasDefaultValue(MediaKind.Video);
        builder.Property(x => x.StreamStatus).HasConversion<int>().HasDefaultValue(StreamStatus.None);
        builder.Property(x => x.StreamKey).HasMaxLength(400);
        builder.Property(x => x.StorageKey).IsRequired().HasMaxLength(300);
    }
}
