using Microsoft.Extensions.Caching.Memory;

namespace SsrsPortal.Subscriptions;

public sealed record SubscriptionDraft(string ReportId, Dictionary<string, string?[]> Values, string[] Defaulted, bool ShowValidation,
    Dictionary<string, string>? FieldErrors = null, string[]? LinkErrors = null, string[]? Changed = null);

// A history entry holds only a random reference. Recheck ownership and catalog
// visibility on every read. No execution token or delivery configuration is stored.
public sealed class SubscriptionDrafts : IDisposable
{
    // Returning to the report must never change what a reload of the editor opens.
    // Both snapshots expire together, regardless of the number of edits.
    private sealed class Entry(SubscriptionDraft initial)
    {
        public SubscriptionDraft Initial { get; } = initial;
        public SubscriptionDraft Report { get; set; } = initial;
        public int Revision { get; set; }
    }

    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 128 });

    public Guid Add(SubscriptionOwner owner, SubscriptionDraft draft)
    {
        var key = Guid.NewGuid();
        cache.Set((owner.TenantId, owner.UserObjectId, key), new Entry(draft),
            new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30) });
        if (!cache.TryGetValue((owner.TenantId, owner.UserObjectId, key), out _))
        {
            throw new SubscriptionValidationException("The subscription editor is busy. Try again in a moment.");
        }
        return key;
    }

    private Entry Find(SubscriptionOwner owner, Guid key) =>
        cache.Get<Entry>((owner.TenantId, owner.UserObjectId, key)) ?? throw new Core.PortalException("notfound", 404);

    public SubscriptionDraft Get(SubscriptionOwner owner, Guid key, int? revision = null)
    {
        var entry = Find(owner, key);
        if (revision == null) { return entry.Initial; }
        lock (entry)
        {
            return revision == entry.Revision ? entry.Report : throw new Core.PortalException("notfound", 404);
        }
    }

    public void UpdateReport(SubscriptionOwner owner, Guid key, int revision, SubscriptionDraft draft)
    {
        var entry = Find(owner, key);
        lock (entry)
        {
            if (draft.ReportId != entry.Initial.ReportId || revision <= entry.Revision) { throw new Core.PortalException("notfound", 404); }
            entry.Report = draft;
            entry.Revision = revision;
        }
    }

    public void Dispose() => cache.Dispose();
}
