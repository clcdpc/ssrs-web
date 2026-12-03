using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SsrsPortal.Security;
using SsrsPortal.Subscriptions;

namespace SsrsPortal.SubscriptionTests;

[TestClass]
public sealed class SubscriptionTenantAuthorizationTests
{
    [TestMethod]
    [DataRow("link")]
    [DataRow("attachment")]
    [DataRow("both")]
    public async Task RestartWithoutOwnersTenantFailsStoredSubscriptionBeforePreparation(string mode)
    {
        var owner = SubscriptionTests.Owner;
        ISubscriptionStore store;
        SubscriptionView view;
        using (var original = SubscriptionTests.Factory())
        {
            using var staff = await original.Login();
            using var response = await staff.Post("/api/subscriptions", new SubscriptionWrite(SubscriptionTests.Definition(mode)));
            response.EnsureSuccessStatusCode();
            view = (await response.Content.ReadFromJsonAsync<SubscriptionView>())!;
            store = original.Services.GetRequiredService<ISubscriptionStore>();
            await SubscriptionTests.Queue(store, owner, view, original.Clock.GetUtcNow());
        }

        using var restarted = SubscriptionTests.Factory(services => services.AddSingleton(store));
        restarted.ConfigurationFile.Document["Entra"]!["AllowedTenantIds"]!.AsArray().RemoveAt(0);
        restarted.ConfigurationFile.Save();
        var worker = restarted.Services.GetRequiredService<SubscriptionWorker>();
        var now = restarted.Clock.GetUtcNow();
        var claim = (await store.ClaimWorkAsync(now, now.AddHours(1), default)).Single();
        await worker.ExecuteAsync(claim.ExecutionId, claim.ClaimId, default);
        var execution = (await store.HistoryAsync(view.Id, owner, default)).Single();
        Assert.AreEqual("Failed", execution.Status);
        Assert.AreEqual("owner-tenant-not-authorized", execution.Diagnostic);
        Assert.AreEqual(1, execution.Attempts);
        Assert.IsNull(execution.SendStartedUtc);
        Assert.IsEmpty(restarted.Mock.Observations);
        Assert.IsEmpty(restarted.Services.GetRequiredService<SyntheticSubscriptionDelivery>().Sent);
        Assert.IsEmpty(await store.ClaimWorkAsync(now.AddDays(1), now.AddDays(2), default));
        var stored = (await store.GetAsync(view.Id, owner, default))!;
        Assert.IsTrue(stored.Enabled);
        Assert.AreEqual(view.Revision, stored.Revision);
        Assert.AreEqual(SubscriptionJson.Write(view.Definition), stored.DefinitionJson);
    }

    [TestMethod]
    public async Task TenantRemovedDuringPreparationFailsBeforeSendMarker()
    {
        using var host = SubscriptionTests.Factory(services => services.AddSingleton<ISubscriptionReportRunner, RemoveTenantAfterPreparation>());
        var owner = SubscriptionTests.Owner;
        var store = host.Services.GetRequiredService<ISubscriptionStore>();
        var view = await host.Services.GetRequiredService<SubscriptionService>().CreateAsync(owner, SubscriptionTests.Definition(), default);
        var id = await SubscriptionTests.Queue(store, owner, view, host.Clock.GetUtcNow());
        await host.Services.GetRequiredService<SubscriptionWorker>().ExecuteAsync(id, default);
        var execution = (await store.HistoryAsync(view.Id, owner, default)).Single();
        Assert.IsTrue(host.Mock.Observations.Any(call => call.Operation == "Render"));
        Assert.AreEqual("Failed", execution.Status);
        Assert.AreEqual("owner-tenant-not-authorized", execution.Diagnostic);
        Assert.IsNull(execution.SendStartedUtc);
        Assert.IsEmpty(host.Services.GetRequiredService<SyntheticSubscriptionDelivery>().Sent);
    }

    private sealed class RemoveTenantAfterPreparation(SubscriptionReportRunner reports, EntraOptions entra) : ISubscriptionReportRunner
    {
        public async Task<PreparedSubscriptionReport> PrepareAsync(SubscriptionDefinition definition, CancellationToken ct)
        {
            var report = await reports.PrepareAsync(definition, ct);
            entra.AllowedTenantIds = ["00000000-0000-0000-0000-000000000004"];
            return report;
        }
    }
}
