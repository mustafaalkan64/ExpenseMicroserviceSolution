using BuildingBlocks.Infrastructure.Persistence;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ExpenseService.Infrastructure.Persistence.Configurations;

public sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        builder.ToTable("tenants");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Code).IsRequired().HasMaxLength(50);

        builder.HasIndex(x => x.Code)
            .IsUnique()
            .HasFilter("\"IsDeleted\" = false");
    }
}

public sealed class ExpenseRequestConfiguration : IEntityTypeConfiguration<ExpenseRequest>
{
    public void Configure(EntityTypeBuilder<ExpenseRequest> builder)
    {
        builder.ToTable("expense_requests");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.RequestedByUserId).IsRequired();
        builder.Property(x => x.RequestedByFullName).IsRequired().HasMaxLength(150);
        builder.Property(x => x.RequestedByEmail).IsRequired().HasMaxLength(256);
        builder.Property(x => x.Category).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.ApprovalStage).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.AmountInTry).HasPrecision(18, 2).IsRequired();

        builder.OwnsOne(x => x.Money, money =>
        {
            money.Property(m => m.Amount)
                .HasColumnName("Amount")
                .HasPrecision(18, 2)
                .IsRequired();

            money.Property(m => m.Currency)
                .HasColumnName("Currency")
                .HasConversion<string>()
                .HasMaxLength(10)
                .IsRequired();
        });

        builder.Property(x => x.Description)
            .HasConversion(
                d => d.Value,
                v => ExpenseDescription.Create(v))
            .HasColumnName("Description")
            .HasMaxLength(ExpenseDescription.MaxLength)
            .IsRequired();

        builder.Property(x => x.RejectionReason)
            .HasConversion(
                r => r == null ? null : r.Value,
                v => v == null ? null : RejectionReason.Create(v))
            .HasColumnName("RejectionReason")
            .HasMaxLength(RejectionReason.MaxLength);

        // Optimistic concurrency via PostgreSQL system column 'xmin' (prevents concurrent approve/reject race conditions)
        builder.Property<uint>("xmin")
            .IsRowVersion();

        builder.HasIndex(x => new { x.TenantId, x.Status, x.Category, x.CreatedAt });
        builder.HasIndex(x => new { x.TenantId, x.RequestedByUserId });
    }
}

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.TenantId).IsRequired();
        builder.Property(x => x.EventType).IsRequired().HasMaxLength(200);
        builder.Property(x => x.RoutingKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Payload).IsRequired();
        builder.Property(x => x.CorrelationId).IsRequired().HasMaxLength(100);

        builder.HasIndex(x => new { x.ProcessedOnUtc, x.OccurredOnUtc });
    }
}
