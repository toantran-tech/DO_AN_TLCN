using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using NpgsqlTypes;
using WashGo.Domain.Entities.Payment;
using WashGo.Domain.Entities.WashOrder;
using WashGo.Domain.Shared.Constants;
using WashGo.Domain.Shared.Enums;

namespace WashGo.EntityFrameworkCore.BuilderConfiguration
{
    public class PaymentTransactionEntityTypeConfiguration : IEntityTypeConfiguration<PaymentTransaction>
    {
        public void Configure(EntityTypeBuilder<PaymentTransaction> builder)
        {
            builder.ToTable(WashGoDbProperties.PaymentTransactions, WashGoDbProperties.Schema);
            builder.HasKey(x => x.Id);
            builder.HasIndex(x => x.SettlementId);
            builder.Property(x => x.Id).HasValueGenerator<SequentialGuidValueGenerator>();
            builder.Property<NpgsqlTsVector>("SearchVector");
            builder.Property(x => x.TransactionReference).HasMaxLength(120).IsRequired();
            builder.HasIndex(x => x.TransactionReference).IsUnique();
            builder.Property(x => x.SessionState).HasDefaultValue(PaymentSessionState.Legacy);
            builder.Property(x => x.IsActiveSession).HasDefaultValue(false);
            builder.Property(x => x.RequiresReconciliation).HasDefaultValue(false);
            builder.Property(x => x.ReconciliationReason).HasMaxLength(500);
            builder.HasIndex(x => new { x.OrderId, x.Purpose }).IsUnique()
                .HasDatabaseName("ux_payment_active_session")
                .HasFilter("is_active_session = true AND is_deleted = false");
            builder.Property(x => x.ProviderTransactionId).HasMaxLength(120);
            builder.Property(x => x.Amount).HasPrecision(18, 2);
            builder.Property(x => x.QuotedCommissionBase).HasColumnType("numeric(18,2)");
            builder.Property(x => x.QuotedStorageCommissionBase).HasColumnType("numeric(18,2)");
            builder.Property(x => x.MerchantCommission).HasColumnType("numeric(18,2)");
            builder.Property(x => x.PlatformFeeCommission).HasColumnType("numeric(18,2)");
            builder.Property(x => x.MerchantCancellationShare).HasColumnType("numeric(18,2)");
            builder.Property(x => x.LaundryAmount).HasPrecision(18, 2);
            builder.Property(x => x.StorageAmount).HasPrecision(18, 2);
            builder.Property(x => x.CancellationAmount).HasPrecision(18, 2);
            builder.Property(x => x.LoyaltyEarnPercent).HasPrecision(5, 2);
            builder.Property(x => x.LoyaltyMaxUsePercent).HasPrecision(5, 2);
            builder.Property(x => x.CommissionRateSnapshot).HasPrecision(5, 2);
            builder.Property(x => x.FinancialSnapshotBasis).HasMaxLength(40);
            builder.Property(x => x.Purpose)
                .HasDefaultValue(PaymentPurpose.Order)
                .HasSentinel((PaymentPurpose)0);
            builder.Property(x => x.PaymentUrl).HasMaxLength(1000);
            builder.Property(x => x.FailureReason).HasMaxLength(500);
            builder.HasIndex(x => x.OrderId);
            builder.HasOne(x => x.Order)
                .WithMany()
                .HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
