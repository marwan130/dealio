namespace Dealio.Infrastructure.Persistence.Configurations;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Dealio.Domain.Entities;
using Dealio.Infrastructure.Persistence.Entities;

public class ProductEmbeddingConfiguration : IEntityTypeConfiguration<ProductEmbedding>
{
    public void Configure(EntityTypeBuilder<ProductEmbedding> builder)
    {
        builder.HasKey(x => x.ProductId);

        builder.Property(x => x.Embedding)
               .HasColumnType("vector(768)")
               .IsRequired();

        builder.Property(x => x.Model)
               .IsRequired()
               .HasMaxLength(100);

        builder.Property(x => x.SourceHash)
               .IsRequired()
               .HasMaxLength(64);

        builder.Property(x => x.UpdatedAtUtc)
               .IsRequired()
               .HasDefaultValueSql("now()");

        // HNSW with cosine ops is the read path for "find the same product in
        // another store", so the index is the point of the table.
        builder.HasIndex(x => x.Embedding)
               .HasDatabaseName("idx_product_embeddings_hnsw")
               .HasMethod("hnsw")
               .HasOperators("vector_cosine_ops");

        builder.HasOne<Product>()
               .WithOne()
               .HasForeignKey<ProductEmbedding>(x => x.ProductId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}
