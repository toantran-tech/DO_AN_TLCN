using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using NpgsqlTypes;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Shared.Constants;

namespace WashGo.EntityFrameworkCore.BuilderConfiguration
{
    public class RefundRequestEntityTypeConfiguration : IEntityTypeConfiguration<RefundRequest>
    {
        public void Configure(EntityTypeBuilder<RefundRequest> builder)
        {
            builder.ToTable(WashGoDbProperties.RefundRequests, WashGoDbProperties.Schema);
            builder.HasKey(x => x.Id);
            builder.HasIndex(x => x.SettlementId);
            builder.Property(x => x.Id).HasValueGenerator<SequentialGuidValueGenerator>();
            builder.Property<NpgsqlTsVector>("SearchVector");
            builder.Property(x => x.Amount).HasPrecision(18, 2);
            builder.Property(x => x.MerchantCommissionReversed).HasColumnType("numeric(18,2)");
            builder.Property(x => x.CommissionRateSnapshot).HasPrecision(5, 2);
            builder.Property(x => x.FinancialSnapshotBasis).HasMaxLength(40);
            builder.HasIndex(x => x.OriginalPaymentTransactionId);
            builder.Property(x => x.IsExcessPayment).HasDefaultValue(false);
            builder.HasIndex(x => new { x.OriginalPaymentTransactionId, x.IsExcessPayment }).IsUnique()
                .HasDatabaseName("ux_refund_excess_payment")
                .HasFilter("is_excess_payment = true AND is_deleted = false");
            builder.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
            builder.Property(x => x.ReviewNote).HasMaxLength(1000);
            builder.Property(x => x.RefundReference).HasMaxLength(120);
            builder.HasIndex(x => x.OrderId);
            builder.HasIndex(x => x.CustomerId);
            builder.HasIndex(x => x.Status);
            builder.HasOne(x => x.Order)
                .WithMany()
                .HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
