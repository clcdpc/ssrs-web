namespace SsrsPortal.Subscriptions;

public interface ISubscriptionStore
{
    Task TouchAsync(SubscriptionOwner owner, CancellationToken ct);
    Task<SubscriptionRow[]> ListAsync(SubscriptionOwner owner, CancellationToken ct);
    Task<SubscriptionRow?> GetAsync(Guid id, SubscriptionOwner owner, CancellationToken ct);
    Task SaveAsync(SubscriptionRow row, int? expectedRevision, CancellationToken ct, DateTimeOffset? observedDueUtc = null, bool requireObservedDue = false);
    Task<SubscriptionExecution[]> HistoryAsync(Guid id, SubscriptionOwner owner, CancellationToken ct);
    Task<SubscriptionRow[]> DueAsync(DateTimeOffset now, CancellationToken ct);
    Task ReconcileAsync(SubscriptionRow row, DateTimeOffset occurrence, DateTimeOffset? next, DateTimeOffset now, CancellationToken ct);
    Task<DispatchClaim[]> ClaimWorkAsync(DateTimeOffset now, DateTimeOffset expires, CancellationToken ct);
    Task ConfirmEnqueueAsync(Guid executionId, Guid claimId, string jobId, CancellationToken ct);
    Task ReleaseClaimAsync(Guid executionId, Guid claimId, CancellationToken ct);
    Task<ISubscriptionLease?> AcquireAsync(Guid executionId, DateTimeOffset now, CancellationToken ct, Guid? claimId = null);
}
public sealed record DispatchClaim(Guid ExecutionId, Guid ClaimId, bool Replaced, bool Recovering);
public interface ISubscriptionLease : IAsyncDisposable
{
    SubscriptionRow Subscription { get; }
    SubscriptionExecution Execution { get; }
    Task<bool> BeginSendAsync(DateTimeOffset now, CancellationToken ct);
    Task FinishAsync(string status, string diagnostic, string? providerId, DateTimeOffset now, DateTimeOffset? retryAt, CancellationToken ct);
}
