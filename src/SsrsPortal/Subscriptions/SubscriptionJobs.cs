using Hangfire;
using Microsoft.Data.SqlClient;
using SsrsPortal.Core;
using SsrsPortal.Security;
using SsrsPortal.Services;

namespace SsrsPortal.Subscriptions;

public sealed class SubscriptionDispatcher(ISubscriptionStore store, IBackgroundJobClient jobs, TimeProvider time,
    SubscriptionOptions options, ILogger<SubscriptionDispatcher> logger)
{
    [Queue("subscriptions")]
    [AutomaticRetry(Attempts = 2)]
    public async Task DispatchAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var row in await store.DueAsync(now, ct))
        {
            var occurrence = row.Definition.Schedule.Latest(row.NextDueUtc!.Value, now);
            if (occurrence != null) { await store.ReconcileAsync(row, occurrence.Value, row.Definition.Schedule.Next(now), now, ct); }
        }
        now = time.GetUtcNow();
        var expires = now.AddSeconds(Math.Max(30 * 60, 2 * options.ExecutionSeconds));
        foreach (var claim in await store.ClaimWorkAsync(now, expires, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (claim.Replaced) { logger.LogWarning("Replacing expired or contended dispatch claim for execution {ExecutionId}.", claim.ExecutionId); }
            if (claim.Recovering) { logger.LogWarning("Dispatching abandoned running execution {ExecutionId}.", claim.ExecutionId); }
            string? jobId;
            try
            {
                jobId = jobs.Enqueue<SubscriptionWorker>(worker => worker.ExecuteAsync(claim.ExecutionId, claim.ClaimId, CancellationToken.None));
            }
            catch (Exception ex)
            {
                // A storage exception can arrive after Hangfire committed the job.
                logger.LogWarning("Enqueue outcome ambiguous for execution {ExecutionId} ({ErrorType}). Retaining claim until pickup or expiry.", claim.ExecutionId, ex.GetType().Name);
                continue;
            }
            try
            {
                if (jobId != null) { await store.ConfirmEnqueueAsync(claim.ExecutionId, claim.ClaimId, jobId, ct); }
                else
                {
                    logger.LogWarning("Hangfire declined enqueue for execution {ExecutionId}. Releasing claim.", claim.ExecutionId);
                    await store.ReleaseClaimAsync(claim.ExecutionId, claim.ClaimId, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Could not record enqueue result for execution {ExecutionId} ({ErrorType}). Recovery will use expiry.", claim.ExecutionId, ex.GetType().Name);
            }
        }
    }
}

public sealed class SubscriptionWorker(ISubscriptionStore store, ISubscriptionReportRunner reports, ISubscriptionDelivery delivery,
    SubscriptionOptions options, EntraOptions entra, TimeProvider time, CatalogService catalog, ILogger<SubscriptionWorker> logger)
{
    [Queue("subscriptions")]
    [AutomaticRetry(Attempts = 0)]
    public Task ExecuteAsync(Guid executionId, CancellationToken stopping) => RunAsync(executionId, null, stopping);

    [Queue("subscriptions")]
    [AutomaticRetry(Attempts = 0)]
    public Task ExecuteAsync(Guid executionId, Guid claimId, CancellationToken stopping) => RunAsync(executionId, claimId, stopping);

    private async Task RunAsync(Guid executionId, Guid? claimId, CancellationToken stopping)
    {
        await using var lease = await store.AcquireAsync(executionId, time.GetUtcNow(), stopping, claimId);
        if (lease == null)
        {
            logger.LogDebug("No lease for subscription execution {ExecutionId}. The job was stale, ineligible or the lock was busy.", executionId);
            return;
        }
        var boundary = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.ExecutionSeconds));
            RequireAuthorizedTenant();
            var definition = lease.Subscription.Definition;
            definition = definition with { Recipients = definition.Recipients.Normalize(options.MaxRecipients) };
            var report = await reports.PrepareAsync(definition, timeout.Token);
            // Current catalog access and owner/definition state must survive rendering.
            await catalog.ResolvePathAsync(definition.ReportPath, timeout.Token);
            RequireAuthorizedTenant();
            if (!await lease.BeginSendAsync(time.GetUtcNow(), timeout.Token))
            { await Finish("Skipped", "changed-before-delivery"); return; }
            boundary = true;
            var result = await delivery.SendAsync(executionId, definition, report, timeout.Token);
            switch (result.Outcome)
            {
                case "Accepted": await Finish("Delivered", "postmark-accepted", result.MessageId); break;
                case "Rejected": await Finish("Failed", "postmark-rejected"); break;
                case "TransientRejected": await Retry("postmark-rate-limited"); break;
                default: await Finish("Unknown", "postmark-outcome-unknown"); break;
            }
        }
        catch (Exception e)
        {
            // Persist only stable diagnostic codes. SOAP, SQL and provider exceptions
            // may contain credentials, recipients, report data or parameter values.
            if (boundary) { await Finish("Unknown", "interrupted-after-send-boundary"); }
            else if (e is OperationCanceledException or HttpRequestException or SqlException ||
                     e is PortalException { Code: "query" or "catalog" or "timeout" or "service" or "capacity" })
            { await Retry(e is PortalException portal ? portal.Code : "pre-delivery-transient"); }
            else
            {
                await Finish("Failed", e switch
                {
                    PortalException portal => portal.Code,
                    SubscriptionValidationException validation => validation.Code,
                    _ => "pre-delivery-failure"
                });
            }
        }
        void RequireAuthorizedTenant()
        {
            if (!entra.AllowsTenant(lease.Subscription.TenantId))
            {
                throw new SubscriptionValidationException("The subscription owner's tenant is no longer authorized.", "owner-tenant-not-authorized");
            }
        }
        async Task Finish(string status, string code, string? messageId = null, DateTimeOffset? retryAt = null)
        {
            using var recording = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await lease.FinishAsync(status, code, messageId, time.GetUtcNow(), retryAt, recording.Token);
            logger.LogInformation("Subscription execution {ExecutionId}: {Status}, diagnostic {Diagnostic}, attempt {Attempt}.", executionId, status, code, lease.Execution.Attempts);
        }
        Task Retry(string code) => lease.Execution.Attempts < options.MaxAttempts
            ? Finish("Pending", code, retryAt: time.GetUtcNow().AddMinutes(Math.Pow(2, lease.Execution.Attempts)))
            : Finish("Failed", code);
    }
}
