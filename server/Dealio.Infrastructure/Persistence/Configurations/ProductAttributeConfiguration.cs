namespace Dealio.Infrastructure.Persistence.Configurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Dealio.Domain.Entities;

public class ProductAttributeConfiguration : IEntityTypeConfiguration<ProductAttribute>
{
    public void Configure(EntityTypeBuilder<ProductAttribute> builder)
    {
        builder.HasKey(x => x.ProductId);

        builder.Property(x => x.Brand).HasMaxLength(80);
        builder.Property(x => x.Model).HasMaxLength(160);
        builder.Property(x => x.Storage).HasMaxLength(40);
        builder.Property(x => x.Color).HasMaxLength(60);
        builder.Property(x => x.Condition).HasMaxLength(30);

        builder.Property(x => x.Source)
               .IsRequired()
               .HasMaxLength(20);

        builder.Property(x => x.ModelName)
               .IsRequired()
               .HasMaxLength(100);

        builder.HasOne<Product>()
               .WithOne()
               .HasForeignKey<ProductAttribute>(x => x.ProductId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
