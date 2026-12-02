using System.Text.RegularExpressions;
using Dapper;
using Hangfire.SqlServer;
using Hangfire;
using Microsoft.Extensions.Logging.Abstractions;
using SsrsPortal.Tests;
using Microsoft.Data.SqlClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SsrsPortal.Security;
using SsrsPortal.Subscriptions;

namespace SsrsPortal.SubscriptionTests;

[TestClass]
public sealed class SqlSubscriptionTests
{
    private static string database = "";
    private static string connectionString = "";
    private SubscriptionOptions options = null!;
    private SqlSubscriptionStore store = null!;
    private SubscriptionOwner owner = null!;
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-03T13:00Z");
    [ClassInitialize]
    public static async Task Initialize(TestContext context)
    {
        if (!OperatingSystem.IsWindows()) { Assert.Inconclusive("Optional integrated SQL Server fixture requires a local Windows SQL Server administrator. Run on the documented SQL qualification host."); }
        var admin = "Server=localhost;Database=master;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=2;Pooling=false";
        await using var db = new SqlConnection(admin);
        try { await db.OpenAsync(); }
        catch (SqlException) { Assert.Inconclusive("Local SQL Server unavailable; run SQL qualification on the documented host."); }
        if (await db.QuerySingleAsync<int>("SELECT IS_SRVROLEMEMBER('sysadmin');") != 1) { Assert.Inconclusive("SQL fixture requires permission to create/drop its isolated test database."); }
        database = "SsrsWeb_SubscriptionTests_" + Guid.NewGuid().ToString("N");
        await db.ExecuteAsync($"CREATE DATABASE [{database}];");
        connectionString = new SqlConnectionStringBuilder(admin) { InitialCatalog = database }.ConnectionString;
        await using var target = new SqlConnection(connectionString); await target.OpenAsync();
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "001-Subscriptions.sql"));
        for (var repeat = 0; repeat < 2; repeat++)
        {
            foreach (var batch in Regex.Split(script, @"^GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            { if (!string.IsNullOrWhiteSpace(batch)) { await target.ExecuteAsync(batch); } }
        }
        await target.ExecuteAsync("CREATE USER [SubscriptionRuntimeTest] WITHOUT LOGIN; ALTER ROLE [SsrsSubscriptionRuntime] ADD MEMBER [SubscriptionRuntimeTest];");
        // The administrator performs Hangfire installation. Runtime hosting turns DDL off.
        _ = new SqlServerStorage(connectionString, new SqlServerStorageOptions { PrepareSchemaIfNecessary = true });
    }
    [ClassCleanup]
    public static async Task Cleanup()
    {
        if (database.Length == 0) { return; }
        if (!Regex.IsMatch(database, @"^SsrsWeb_SubscriptionTests_[a-f0-9]{32}$")) { throw new InvalidOperationException("Unexpected test database."); }
        SqlConnection.ClearAllPools();
        await using var db = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" }.ConnectionString);
        await db.OpenAsync();
        await db.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
    }
    [TestInitialize]
    public async Task Before()
    {
        // Dispatch scans the whole fixture database, including work left by earlier cases.
        await using var db = new SqlConnection(connectionString);
        await db.ExecuteAsync("DELETE FROM [subscriptions].[Execution]; DELETE FROM [subscriptions].[Subscription];");
        options = SubscriptionTests.Options; options.ConnectionString = connectionString; store = new(options);
        owner = SubscriptionTests.Owner with { UserObjectId = Guid.NewGuid() };
        await store.TouchAsync(owner, default);
    }
    private async Task<SubscriptionRow> Row(bool recurring = false)
    {
        var definition = SubscriptionTests.Definition();
        if (recurring) { definition = definition with { Schedule = new("interval", new DateTime(2020, 1, 1, 8, 0, 0), Every: 5) }; }
        var row = new SubscriptionRow { Id = Guid.NewGuid(), TenantId = owner.TenantId, UserObjectId = owner.UserObjectId, Revision = 1, Enabled = true,
            DefinitionJson = SubscriptionJson.Write(definition), NextDueUtc = recurring ? DateTimeOffset.Parse("2020-01-01T13:00Z") : Now.AddHours(-1) };
        await store.SaveAsync(row, null, default); return row;
    }
    private async Task<Guid> Queue(SubscriptionRow row, DateTimeOffset? next = null)
    {
        await store.ReconcileAsync(row, row.NextDueUtc!.Value, next, Now, default);
        return (await store.HistoryAsync(row.Id, owner, default)).Single().Id;
    }
    [TestMethod]
    public async Task MigrationsIdempotentAndRuntimeCannotRevokeOrAlterOwner()
    {
        await using var db = new SqlConnection(connectionString); await db.OpenAsync();
        Assert.AreEqual(3, await db.QuerySingleAsync<int>("SELECT [Version] FROM [subscriptions].[SchemaVersion] WHERE [Id]=1;"));
        Assert.AreEqual(9, await db.QuerySingleAsync<int>("SELECT [Version] FROM [HangFire].[Schema];"));
        var permissions = (await db.QueryAsync<int>("""
            EXECUTE AS USER='SubscriptionRuntimeTest';
            SELECT HAS_PERMS_BY_NAME('dbo.RevokeSubscriptionsForEntraUser','OBJECT','EXECUTE')
            UNION ALL SELECT HAS_PERMS_BY_NAME('subscriptions.Owner','OBJECT','UPDATE')
            UNION ALL SELECT HAS_PERMS_BY_NAME('subscriptions.SchemaVersion','OBJECT','UPDATE')
            UNION ALL SELECT HAS_PERMS_BY_NAME('subscriptions.TouchOwner','OBJECT','EXECUTE')
            UNION ALL SELECT HAS_PERMS_BY_NAME('subscriptions.Subscription','OBJECT','UPDATE');
            REVERT;
            """)).ToArray();
        CollectionAssert.AreEqual(new[] { 0, 0, 0, 1, 1 }, permissions);
    }
    [TestMethod]
    public async Task ConcurrentReconciliationCreatesOneLatestCatchup()
    {
        var row = await Row(true); var latest = row.Definition.Schedule.Latest(row.NextDueUtc!.Value, Now)!.Value;
        await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => store.ReconcileAsync(row, latest, row.Definition.Schedule.Next(Now), Now, default)));
        var history = await store.HistoryAsync(row.Id, owner, default);
        Assert.AreEqual(1, history.Length); Assert.AreEqual(Now, history[0].OccurrenceUtc);
        Assert.AreEqual(Now.AddMinutes(5), (await store.GetAsync(row.Id, owner, default))!.NextDueUtc);
    }
    [TestMethod]
    public async Task ClaimedThenInterruptedOldOccurrenceIsSupersededAfterLongOutage()
    {
        var row = await Row(true); var original = row.NextDueUtc!.Value;
        var id = await Queue(row, original.AddMinutes(5));
        await using (var claimed = await store.AcquireAsync(id, Now, default)) { Assert.IsNotNull(claimed); }
        var fresh = (await store.GetAsync(row.Id, owner, default))!;
        await store.ReconcileAsync(fresh, Now, Now.AddMinutes(5), Now, default);
        var history = await store.HistoryAsync(row.Id, owner, default);
        Assert.AreEqual("Pending", history[0].Status); Assert.AreEqual(Now, history[0].OccurrenceUtc);
        Assert.AreEqual("Skipped", history[1].Status);
        Assert.IsNull(await store.AcquireAsync(id, Now, default));
    }
    [TestMethod]
    public async Task ActiveWorkerPreventsConcurrentClaimAndReconciliation()
    {
        var row = await Row(); var id = await Queue(row, Now);
        await using var first = await store.AcquireAsync(id, Now, default); Assert.IsNotNull(first);
        var competitors = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => store.AcquireAsync(id, Now, default)));
        Assert.IsTrue(competitors.All(c => c == null));
        var fresh = (await store.GetAsync(row.Id, owner, default))!;
        await store.ReconcileAsync(fresh, Now, Now.AddHours(1), Now, default);
        Assert.AreEqual(1, (await store.HistoryAsync(row.Id, owner, default)).Length);
        Assert.IsTrue(await first.BeginSendAsync(Now, default));
        await first.FinishAsync("Delivered", "test-accepted", "provider-id", Now, null, default);
    }
    [TestMethod]
    public async Task RestartAfterSendMarkerBecomesUnknownWithoutSecondSend()
    {
        var row = await Row(); var id = await Queue(row);
        await using (var first = await store.AcquireAsync(id, Now, default)) { Assert.IsTrue(await first!.BeginSendAsync(Now, default)); }
        Assert.IsNull(await store.AcquireAsync(id, Now, default));
        var history = (await store.HistoryAsync(row.Id, owner, default)).Single(); Assert.AreEqual("Unknown", history.Status); Assert.AreEqual(1, history.Attempts);
    }
    [TestMethod]
    public async Task RevocationDisablesAndPreventsCreationAndInProgressUnsentWork()
    {
        var row = await Row(); var id = await Queue(row);
        var first = await store.AcquireAsync(id, Now, default);
        await Revoke(); await Revoke();
        Assert.IsFalse(await first!.BeginSendAsync(Now, default));
        await first.DisposeAsync();
        Assert.IsFalse((await store.GetAsync(row.Id, owner, default))!.Enabled);
        await store.TouchAsync(owner with { UserEmail = "updated@example.invalid" }, default);
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => Row());
        await using var db = new SqlConnection(connectionString);
        Assert.AreEqual(2, await db.QuerySingleAsync<int>("SELECT COUNT(*) FROM [subscriptions].[OwnerAudit] WHERE [TenantId]=@TenantId AND [UserObjectId]=@UserObjectId;", owner));
    }
    private async Task Revoke()
    {
        await using var db = new SqlConnection(connectionString);
        await db.ExecuteAsync("EXEC [dbo].[RevokeSubscriptionsForEntraUser] @TenantId,@UserObjectId,@Reason;", new { owner.TenantId, owner.UserObjectId, Reason = "Synthetic qualification" });
    }
    [TestMethod]
    public async Task RevocationWaitsForAlreadyAdmittedSendAndThenFencesFurtherSends()
    {
        var row = await Row(); var id = await Queue(row);
        var lease = await store.AcquireAsync(id, Now, default); Assert.IsTrue(await lease!.BeginSendAsync(Now, default));
        var revocation = Revoke();
        await Task.Delay(150); Assert.IsFalse(revocation.IsCompleted);
        await lease.FinishAsync("Delivered", "test-accepted", "provider-id", Now, null, default); await lease.DisposeAsync();
        await revocation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse((await store.GetAsync(row.Id, owner, default))!.Enabled);
        Assert.IsNull(await store.AcquireAsync(id, Now, default));
    }
    [TestMethod]
    public async Task RevisionCheckAndOwnerIdentityCannotBeBypassed()
    {
        var row = await Row();
        Assert.IsNull(await store.GetAsync(row.Id, owner with { TenantId = Guid.NewGuid() }, default));
        Assert.IsNull(await store.GetAsync(row.Id, owner with { UserObjectId = Guid.NewGuid() }, default));
        row.Revision = 2; await store.SaveAsync(row, 1, default);
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => store.SaveAsync(row, 1, default));
    }
    [TestMethod]
    public async Task ConcurrentEditAndClaimCannotReviveCancelledPendingWork()
    {
        for (var repeat = 0; repeat < 10; repeat++)
        {
            var row = await Row(); var id = await Queue(row);
            row.Enabled = false; row.NextDueUtc = null; row.Revision++;
            var claiming = store.AcquireAsync(id, Now, default);
            await store.SaveAsync(row, 1, default);
            await using var lease = await claiming;
            if (lease != null) { Assert.IsFalse(await lease.BeginSendAsync(Now, default)); }
            Assert.IsFalse((await store.GetAsync(row.Id, owner, default))!.Enabled);
        }
    }
    [TestMethod]
    public async Task SameOwnerGateContentionIsRetryableWithoutSkippingOccurrence()
    {
        var row = await Row(); var otherRow = await Row(); var firstId = await Queue(row); var secondId = await Queue(otherRow);
        var first = await store.AcquireAsync(firstId, Now, default); Assert.IsTrue(await first!.BeginSendAsync(Now, default));
        await using var second = await store.AcquireAsync(secondId, Now, default);
        try
        {
            var failure = await Assert.ThrowsAsync<SsrsPortal.Core.PortalException>(() => second!.BeginSendAsync(Now, default));
            Assert.AreEqual("capacity", failure.Code);
            var waiting = (await store.HistoryAsync(otherRow.Id, owner, default)).Single(); Assert.AreEqual("Running", waiting.Status); Assert.IsNull(waiting.SendStartedUtc);
        }
        finally { await first.DisposeAsync(); }
        Assert.IsTrue(await second!.BeginSendAsync(Now, default));
        await second.FinishAsync("Delivered", "test-accepted", "provider-id", Now, null, default);
    }
    [TestMethod]
    public async Task ReinstatementLeavesExistingSubscriptionsPausedAndAllowsNewOnes()
    {
        var row = await Row(); await Revoke();
        await using var db = new SqlConnection(connectionString);
        await db.ExecuteAsync("EXEC [dbo].[ReinstateSubscriptionsForEntraUser] @TenantId,@UserObjectId,@Reason;", new { owner.TenantId, owner.UserObjectId, Reason = "Synthetic reinstatement" });
        Assert.IsFalse((await store.GetAsync(row.Id, owner, default))!.Enabled);
        Assert.IsNotNull(await Row());
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DispatcherAdvancementDuringManagementCannotRewindDueStateOrCancelClaimedOccurrence(bool enable)
    {
        using var h = new Harness(); h.Clock.Advance(Now - h.Clock.GetUtcNow());
        var row = await Row(true); await h.Catalog.BrowseAsync(default);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Mock.TargetResponseGates["GetItemParameters|" + row.Definition.ReportPath] = release.Task;
        var service = new SubscriptionService(store, SubscriptionTests.Runner(h, options), options, h.Clock, h.Catalog, h.Parameters);
        var edit = enable ? service.StateAsync(row.Id, owner, new(true, row.Revision), false, default)
            : service.UpdateAsync(row.Id, owner, new(row.Definition with { Name = "Racing edit" }, row.Revision), default);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!h.Mock.Observations.Any(observation => observation.Operation == "GetItemParameters")) { await Task.Delay(10, deadline.Token); }
            await store.ReconcileAsync(row, Now, Now.AddMinutes(5), Now, default);
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => edit);
        var committed = (await store.GetAsync(row.Id, owner, default))!;
        Assert.AreEqual(Now.AddMinutes(5), committed.NextDueUtc); Assert.AreEqual(row.Revision, committed.Revision);
        Assert.AreEqual(row.Definition.Name, committed.Definition.Name);
        Assert.AreEqual("Pending", (await store.HistoryAsync(row.Id, owner, default)).Single().Status);
    }
    private sealed class WorkerActivator(SubscriptionWorker worker) : JobActivator
    {
        public override object ActivateJob(Type jobType) => jobType == typeof(SubscriptionWorker) ? worker : throw new InvalidOperationException("Unexpected test job.");
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DurableHangfireQueueProcessesSubscriptionThroughRealSqlAndSyntheticDelivery(bool legacy)
    {
        using var h = new Harness(); h.Clock.Advance(Now - h.Clock.GetUtcNow());
        var row = await Row(); var id = await Queue(row);
        var delivery = new SyntheticSubscriptionDelivery();
        var worker = SubscriptionTests.Worker(h, store, SubscriptionTests.Runner(h, options), delivery, options);
        var storage = new SqlServerStorage(connectionString, new SqlServerStorageOptions { PrepareSchemaIfNecessary = false, QueuePollInterval = TimeSpan.FromSeconds(1) });
        var client = new BackgroundJobClient(storage);
        string jobId;
        if (legacy) { jobId = client.Enqueue<SubscriptionWorker>(job => job.ExecuteAsync(id, CancellationToken.None)); }
        else
        {
            await using var db = new SqlConnection(connectionString);
            var previous = await db.ExecuteScalarAsync<long>("SELECT ISNULL(MAX(Id),0) FROM [HangFire].[Job];");
            var dispatcher = new SubscriptionDispatcher(store, client, h.Clock, options, NullLogger<SubscriptionDispatcher>.Instance);
            // The first job must keep its place even after several 30-minute claim windows.
            for (var cycle = 0; cycle < 4; cycle++)
            {
                await dispatcher.DispatchAsync(default);
                h.Clock.Advance(TimeSpan.FromMinutes(35));
            }
            jobId = await db.QuerySingleAsync<string>("SELECT CONVERT(varchar(20),Id) FROM [HangFire].[Job] WHERE Id>@previous;", new { previous });
        }
        // Enqueue while no processor is running, then start the real persistent queue.
        using var server = new BackgroundJobServer(new BackgroundJobServerOptions
        {
            WorkerCount = 2, Queues = ["subscriptions"], Activator = new WorkerActivator(worker),
            ShutdownTimeout = TimeSpan.FromSeconds(5), CancellationCheckInterval = TimeSpan.FromSeconds(1)
        }, storage);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var jobs = storage.GetConnection();
        while (jobs.GetJobData(jobId)?.State != "Succeeded") { await Task.Delay(50, deadline.Token); }
        Assert.AreEqual(1, delivery.Sent.Count);
        var outcome = (await store.HistoryAsync(row.Id, owner, default)).Single();
        Assert.AreEqual("Delivered", outcome.Status);
        Assert.AreEqual(1, outcome.Attempts);
        await worker.ExecuteAsync(id, default); Assert.AreEqual(1, delivery.Sent.Count);
    }

    [TestMethod]
    public async Task MatchingPickupOnBusyLockRecoversOnNextDispatchWithoutSpendingAnAttempt()
    {
        var row = await Row(); var id = await Queue(row);
        var claim = (await store.ClaimWorkAsync(Now, Now.AddMinutes(30), default)).Single();
        var storage = new SqlServerStorage(connectionString, new SqlServerStorageOptions { PrepareSchemaIfNecessary = false });
        var client = new BackgroundJobClient(storage);
        var jobId = client.Enqueue<SubscriptionWorker>(job => job.ExecuteAsync(id, claim.ClaimId, CancellationToken.None));
        await store.ConfirmEnqueueAsync(id, claim.ClaimId, jobId, default);
        var next = Now.AddMinutes(1);
        using var h = new Harness(); h.Clock.Advance(Now - h.Clock.GetUtcNow());
        var delivery = new SyntheticSubscriptionDelivery();
        var worker = SubscriptionTests.Worker(h, store, SubscriptionTests.Runner(h, options), delivery, options);
        await using (var holder = new SqlConnection(connectionString))
        {
            await holder.OpenAsync();
            Assert.IsTrue(await SqlSubscriptionStore.Gate(holder, "ssrs-subscription:" + row.Id.ToString("D"), default));
            await worker.ExecuteAsync(id, Guid.NewGuid(), default);
            Assert.AreEqual(jobId, await holder.QuerySingleAsync<string>("SELECT CONVERT(varchar(20),DispatchJobId) FROM subscriptions.Execution WHERE Id=@id;", new { id }));
            await worker.ExecuteAsync(id, claim.ClaimId, default);
            Assert.IsEmpty(await store.ClaimWorkAsync(next, next.AddMinutes(30), default));
        }
        Assert.AreEqual(0, (await store.HistoryAsync(row.Id, owner, default)).Single().Attempts);
        // Confirmation can arrive after the contended worker has already returned.
        await store.ConfirmEnqueueAsync(id, claim.ClaimId, jobId, default);
        var replacement = (await store.ClaimWorkAsync(next, next.AddMinutes(30), default)).Single();
        await store.ConfirmEnqueueAsync(id, claim.ClaimId, jobId, default);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await worker.ExecuteAsync(id, claim.ClaimId, default);
        await worker.ExecuteAsync(id, replacement.ClaimId, default);
        Assert.AreEqual(1, delivery.Sent.Count);
        Assert.AreEqual(1, (await store.HistoryAsync(row.Id, owner, default)).Single().Attempts);
        client.Delete(jobId);
    }

    [TestMethod]
    public async Task ExpiredClaimRecoversWhenConfirmedJobWasDeleted()
    {
        var row = await Row(); var id = await Queue(row);
        var expires = Now.AddMinutes(30);
        var claim = (await store.ClaimWorkAsync(Now, expires, default)).Single();
        var storage = new SqlServerStorage(connectionString, new SqlServerStorageOptions { PrepareSchemaIfNecessary = false });
        var client = new BackgroundJobClient(storage);
        var jobId = client.Enqueue<SubscriptionWorker>(job => job.ExecuteAsync(id, claim.ClaimId, CancellationToken.None));
        await store.ConfirmEnqueueAsync(id, claim.ClaimId, jobId, default);
        Assert.IsEmpty(await store.ClaimWorkAsync(expires, expires.AddMinutes(30), default));
        Assert.IsTrue(client.Delete(jobId));
        var replacement = (await store.ClaimWorkAsync(expires, expires.AddMinutes(30), default)).Single();
        Assert.AreNotEqual(claim.ClaimId, replacement.ClaimId);
        Assert.IsNull(await store.AcquireAsync(id, expires, default, claim.ClaimId));
        await using var lease = await store.AcquireAsync(id, expires, default, replacement.ClaimId);
        Assert.IsNotNull(lease);
        Assert.AreEqual(1, lease.Execution.Attempts);
    }

    [TestMethod]
    public async Task ConcurrentDispatchClaimsFillDistinctBatchesAndLeaveRoomForNewWork()
    {
        var row = await Row();
        await using var db = new SqlConnection(connectionString);
        await db.ExecuteAsync("""
            ;WITH numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<205)
            INSERT [subscriptions].[Execution] ([Id],[SubscriptionId],[Revision],[OccurrenceUtc],[Status],[AvailableUtc])
            SELECT NEWID(),@id,1,DATEADD(minute,n,@now),'Pending',@now FROM numbers OPTION (MAXRECURSION 205);
            """, new { row.Id, now = Now });
        var batches = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => store.ClaimWorkAsync(Now, Now.AddHours(1), default)));
        Assert.IsTrue(batches.All(batch => batch.Length <= 100));
        var claims = batches.SelectMany(batch => batch).ToList();
        // READPAST may defer rows locked by a competing batch until the next cycle.
        while (claims.Count < 205)
        {
            var next = await store.ClaimWorkAsync(Now, Now.AddHours(1), default);
            Assert.IsTrue(next.Length is > 0 and <= 100);
            claims.AddRange(next);
        }
        Assert.AreEqual(205, claims.Count);
        Assert.AreEqual(205, claims.Select(c => c.ExecutionId).Distinct().Count());
        Assert.AreEqual(205, claims.Select(c => c.ClaimId).Distinct().Count());
        var newer = await Queue(await Row());
        Assert.AreEqual(newer, (await store.ClaimWorkAsync(Now.AddMinutes(1), Now.AddHours(1), default)).Single().ExecutionId);
    }

    [TestMethod]
    [DataRow(false, true, "Delivered", "postmark-accepted")]
    [DataRow(false, false, "Failed", "owner-tenant-not-authorized")]
    [DataRow(true, true, "Unknown", "interrupted-after-send-boundary")]
    [DataRow(true, false, "Unknown", "interrupted-after-send-boundary")]
    public async Task ExpiryFencesStaleJobsAndRecoveryHonorsLeaseAndSendBoundary(bool crossedBoundary, bool tenantAllowed, string status, string diagnostic)
    {
        var row = await Row(); var id = await Queue(row);
        var expires = Now.AddMinutes(30);
        var abandoned = (await store.ClaimWorkAsync(Now, expires, default)).Single();
        Assert.IsEmpty(await store.ClaimWorkAsync(expires.AddTicks(-1), expires.AddHours(1), default));
        var replacement = (await store.ClaimWorkAsync(expires, expires.AddHours(1), default)).Single();
        Assert.IsTrue(replacement.Replaced);
        await store.ReleaseClaimAsync(id, abandoned.ClaimId, default);
        Assert.IsNull(await store.AcquireAsync(id, expires, default, abandoned.ClaimId));
        Assert.IsNull(await store.AcquireAsync(id, expires, default)); // A queued v1 job.
        Assert.AreEqual(0, (await store.HistoryAsync(row.Id, owner, default)).Single().Attempts);
        var later = expires.AddDays(1);
        await using (var active = await store.AcquireAsync(id, expires, default, replacement.ClaimId))
        {
            Assert.IsNotNull(active);
            if (crossedBoundary) { Assert.IsTrue(await active.BeginSendAsync(expires, default)); }
            for (var cycle = 0; cycle < 3; cycle++)
            { Assert.IsEmpty(await store.ClaimWorkAsync(later.AddMinutes(cycle), later.AddHours(1), default)); }
        }
        var recovery = (await store.ClaimWorkAsync(later, later.AddHours(1), default)).Single();
        Assert.IsTrue(recovery.Recovering);
        using var h = new Harness(); h.Clock.Advance(later - h.Clock.GetUtcNow());
        var delivery = new SyntheticSubscriptionDelivery();
        var entra = new EntraOptions { AllowedTenantIds = [tenantAllowed ? owner.TenantId.ToString("D") : "00000000-0000-0000-0000-000000000004"] };
        var worker = SubscriptionTests.Worker(h, store, SubscriptionTests.Runner(h, options), delivery, options, entra);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => worker.ExecuteAsync(id, recovery.ClaimId, default)));
        await worker.ExecuteAsync(id, replacement.ClaimId, default);
        var outcome = (await store.HistoryAsync(row.Id, owner, default)).Single();
        Assert.AreEqual(status, outcome.Status);
        Assert.AreEqual(diagnostic, outcome.Diagnostic);
        Assert.AreEqual(crossedBoundary ? 1 : 2, outcome.Attempts);
        Assert.AreEqual(status == "Delivered" ? 1 : 0, delivery.Sent.Count);
        Assert.IsEmpty(await store.ClaimWorkAsync(later, later.AddHours(1), default));
    }

    [TestMethod]
    [DataRow("edit")]
    [DataRow("pause")]
    [DataRow("delete")]
    [DataRow("revoke")]
    public async Task ManagementCancelsOutstandingDispatchWithoutAnAttempt(string change)
    {
        var row = await Row(); var id = await Queue(row);
        var claim = (await store.ClaimWorkAsync(Now, Now.AddHours(1), default)).Single();
        if (change == "revoke") { await Revoke(); }
        else
        {
            row.Revision++; row.Enabled = change == "edit"; row.Deleted = change == "delete"; row.NextDueUtc = null;
            await store.SaveAsync(row, row.Revision - 1, default);
        }
        Assert.IsNull(await store.AcquireAsync(id, Now, default, claim.ClaimId));
        await using var db = new SqlConnection(connectionString);
        Assert.AreEqual(1, await db.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM [subscriptions].[Execution] WHERE Id=@id AND Status='Skipped'
              AND Attempts=0 AND DispatchClaimId IS NULL AND DispatchExpiresUtc IS NULL;
            """, new { id }));
    }
}
