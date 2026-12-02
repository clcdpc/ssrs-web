using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SsrsPortal.Subscriptions;
using SsrsPortal.Tests;

namespace SsrsPortal.SubscriptionTests;

[TestClass]
public sealed class DispatchTests
{
    private sealed class QueueClient : IBackgroundJobClient
    {
        public List<Job> Requests { get; } = [];
        public Func<Job, string?> CreateJob { get; set; } = _ => "queued";
        public string? Create(Job job, IState state)
        {
            Requests.Add(job);
            return CreateJob(job);
        }
        public bool ChangeState(string jobId, IState state, string expectedState) => throw new NotSupportedException();
    }

    private static async Task Add(SyntheticSubscriptionStore store, DateTimeOffset now)
    {
        var owner = SubscriptionTests.Owner;
        var row = new SubscriptionRow { Id = Guid.NewGuid(), TenantId = owner.TenantId, UserObjectId = owner.UserObjectId,
            Enabled = true, Revision = 1, DefinitionJson = SubscriptionJson.Write(SubscriptionTests.Definition()), NextDueUtc = now };
        await store.SaveAsync(row, null, default);
        await store.ReconcileAsync(row, now, null, now, default);
    }

    [TestMethod]
    public async Task BackloggedJobSurvivesRepeatedDispatchAndRetryWaitsForAvailability()
    {
        using var h = new Harness();
        var options = SubscriptionTests.Options;
        var store = new SyntheticSubscriptionStore(options);
        var jobs = new QueueClient();
        var dispatcher = new SubscriptionDispatcher(store, jobs, h.Clock, options, NullLogger<SubscriptionDispatcher>.Instance);
        await Add(store, h.Clock.GetUtcNow());
        for (var cycle = 0; cycle < 10; cycle++)
        {
            await dispatcher.DispatchAsync(default);
            h.Clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.AreEqual(1, jobs.Requests.Count);
        await Add(store, h.Clock.GetUtcNow());
        await dispatcher.DispatchAsync(default);
        Assert.AreEqual(2, jobs.Requests.Count);

        var first = jobs.Requests[0];
        var id = (Guid)first.Args[0];
        var claim = (Guid)first.Args[1];
        var delivery = new SyntheticSubscriptionDelivery { Outcome = "TransientRejected" };
        var worker = new SubscriptionWorker(store, SubscriptionTests.Runner(h, options), delivery, options, h.Clock, h.Catalog, NullLogger<SubscriptionWorker>.Instance);
        await worker.ExecuteAsync(id, claim, default);
        await worker.ExecuteAsync(id, claim, default);
        Assert.AreEqual(1, delivery.Sent.Count);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await dispatcher.DispatchAsync(default);
        Assert.AreEqual(2, jobs.Requests.Count);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await dispatcher.DispatchAsync(default);
        Assert.AreEqual(3, jobs.Requests.Count);
        Assert.AreEqual(id, jobs.Requests[2].Args[0]);
        Assert.AreNotEqual(claim, jobs.Requests[2].Args[1]);
    }

    [TestMethod]
    public async Task DeclinedEnqueueReleasesOnlyItsClaimAndAmbiguousJobCanStillRun()
    {
        using var h = new Harness();
        var options = SubscriptionTests.Options;
        var store = new SyntheticSubscriptionStore(options);
        var jobs = new QueueClient();
        jobs.CreateJob = _ => jobs.Requests.Count switch { 1 => null, 2 => throw new IOException(), _ => "queued" };
        var dispatcher = new SubscriptionDispatcher(store, jobs, h.Clock, options, NullLogger<SubscriptionDispatcher>.Instance);
        for (var i = 0; i < 3; i++) { await Add(store, h.Clock.GetUtcNow()); }
        await dispatcher.DispatchAsync(default);
        Assert.AreEqual(3, jobs.Requests.Count);
        await dispatcher.DispatchAsync(default);
        Assert.AreEqual(4, jobs.Requests.Count);
        Assert.AreEqual(jobs.Requests[0].Args[0], jobs.Requests[3].Args[0]);
        Assert.AreNotEqual(jobs.Requests[0].Args[1], jobs.Requests[3].Args[1]);

        var delivery = new SyntheticSubscriptionDelivery();
        var worker = new SubscriptionWorker(store, SubscriptionTests.Runner(h, options), delivery, options, h.Clock, h.Catalog, NullLogger<SubscriptionWorker>.Instance);
        var ambiguous = jobs.Requests[1];
        await worker.ExecuteAsync((Guid)ambiguous.Args[0], (Guid)ambiguous.Args[1], default);
        Assert.AreEqual(1, delivery.Sent.Count);
        h.Clock.Advance(TimeSpan.FromMinutes(30));
        await dispatcher.DispatchAsync(default);
        Assert.AreEqual(6, jobs.Requests.Count); // Only the two jobs still waiting in the queue expired.
    }
}
