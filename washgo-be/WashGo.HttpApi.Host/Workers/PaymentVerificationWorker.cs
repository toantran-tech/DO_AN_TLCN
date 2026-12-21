using WashGo.Application.Features.PaymentApplication.Services;
using WashGo.EntityFrameworkCore.WorkSignals;

namespace WashGo.HttpApi.Host.Workers;

/// <summary>
/// Verifies payment sessions with the gateway when an operation is committed and at each operation's retry
/// or lease time. Keep <c>Payment:Verification:Enabled</c> on in real environments: pending operations need it.
/// </summary>
public class PaymentVerificationWorker(IServiceScopeFactory scopes, BackgroundWorkSignals signals, IConfiguration config,
    ILogger<PaymentVerificationWorker> logger) : WakeableWorker(signals, config, logger)
{
    protected override BackgroundWork Work => BackgroundWork.PaymentVerification;

    protected override bool Enabled => Configuration.GetValue("Payment:Verification:Enabled", true);

    protected override async Task<WorkerPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IPaymentVerificationRunner>();
        if (await runner.DrainVerificationAsync() >= PaymentAppService.VerificationBatchSize) return WorkerPass.Continue;
        return new WorkerPass(false, await runner.NextVerificationDueAsync());
    }
}
