using Microsoft.Extensions.Caching.Memory;

namespace SsrsPortal.Subscriptions;

public sealed record SubscriptionDraft(string ReportId, Dictionary<string, string?[]> Values, string[] Defaulted, bool ShowValidation);

// A history entry holds only a random reference. Recheck ownership and catalog
// visibility on every read. No execution token or delivery configuration is stored.
public sealed class SubscriptionDrafts : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 128 });

    public Guid Add(SubscriptionOwner owner, SubscriptionDraft draft)
    {
        var key = Guid.NewGuid();
        cache.Set((owner.TenantId, owner.UserObjectId, key), draft,
            new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30) });
        if (!cache.TryGetValue((owner.TenantId, owner.UserObjectId, key), out _))
        {
            throw new SubscriptionValidationException("The subscription editor is busy. Try again in a moment.");
        }
        return key;
    }

    public SubscriptionDraft Get(SubscriptionOwner owner, Guid key) =>
        cache.Get<SubscriptionDraft>((owner.TenantId, owner.UserObjectId, key)) ?? throw new Core.PortalException("notfound", 404);

    public void Dispose() => cache.Dispose();
}
