using System;
using WashGo.Domain.Shared.Enums;
using System.Threading.Tasks;
using System.Collections.Generic;
using Volo.Abp.Application.Services;
using WashGo.Application.Contracts.Features.PaymentContracts.Commands;
using WashGo.Application.Contracts.Features.PaymentContracts.Results;
using WashGo.Core.Domain.Shared.Bases;
using WashGo.Application.Contracts.Features.PaymentContracts.Queries;

namespace WashGo.Application.Contracts.Features.PaymentContracts.Services
{
    public interface IPaymentAppService : IApplicationService
    {
        Task<BaseResponse<OrderPaymentOverviewDto>> GetOrderPaymentOverviewAsync(Guid orderId);
        Task<Dictionary<Guid, OrderPaymentOverviewTotals>> GetOrderPaymentOverviewTotalsAsync(Guid[] orderIds);
        Task<BaseResponse<OrderPaymentSummaryDto>> GetOrderPaymentSummaryAsync(Guid orderId, long pointsToRedeem);
        Task<BaseResponse<PaymentResultDto>> CreateCombinedPaymentAsync(CreatePaymentCommand command);
        Task<BaseResponse<PaymentSessionDto?>> GetActiveSessionAsync(Guid orderId, PaymentPurpose purpose);
        Task<BaseResponse<PaymentQuoteDto>> QuotePaymentAsync(Guid orderId, PaymentPurpose purpose, long pointsToRedeem);
        Task<BaseResponse<PaymentVerificationDto>> VerifySessionAsync(Guid orderId, VerifyPaymentSessionCommand command);
        Task<BaseResponse<PaymentVerificationDto>> GetVerificationAsync(Guid operationId);
        Task<BaseResponse<PaymentResultDto>> CreatePaymentAsync(CreatePaymentCommand command);
        Task<BaseResponse<PaymentResultDto>> CreateCancellationFeePaymentAsync(CreatePaymentCommand command);
        Task<BaseResponse<PaymentResultDto>> CreateOverdueFeePaymentAsync(CreateOverdueFeePaymentCommand command);
        Task<BaseResponse<PaymentResultDto>> HandleCallbackAsync(PaymentCallbackCommand command);
        Task<VnPayIpnResultDto> HandleVnPayIpnAsync(IReadOnlyDictionary<string, string> parameters);
        /// <summary>False when the IPN signature/partner is invalid (the endpoint answers 400).</summary>
        Task<bool> HandleMomoIpnAsync(MomoIpnCommand ipn);
        /// <summary>FE result URL for a browser return from the gateway, or null when the FE origin is not safely configured.</summary>
        Task<string?> ResolveReturnRedirectAsync(PaymentMethod method, IReadOnlyDictionary<string, string> parameters);
        Task<BaseResponse<PaymentOutcomeDto>> GetOutcomeAsync(Guid orderId, PaymentPurpose purpose, Guid? sessionId);
        Task<BaseResponse<RefundRequestDto>> CreateRefundRequestAsync(CreateRefundRequestCommand command);
        Task<BaseResponse<List<RefundRequestDto>>> GetRefundRequestsAsync(bool mineOnly, RefundRequestStatus? status = null);
        Task<BaseResponse<RefundRequestDto>> GetRefundRequestAsync(Guid id);
        Task<PaginatedResult<RefundRequestDto>> FilterRefundRequestsAsync(RefundFilterQuery query);
        Task<PaginatedResult<PaymentReconciliationDto>> GetReconciliationsAsync(int page, int take, bool includeResolved);
        Task<BaseResponse<RefundRequestDto>> ReviewRefundRequestAsync(Guid id, ReviewRefundRequestCommand command);
        Task<BaseResponse<RefundRequestDto>> ConfirmRefundedAsync(Guid id, ConfirmRefundCommand command);
    }
}
