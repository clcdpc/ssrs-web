using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class SessionAdmissionTests
{
    private const int MiB = 1024 * 1024;

    [TestMethod]
    [DataRow(24, 16, 32, 88)]
    [DataRow(20, 16, 32, 84)]
    [DataRow(24, 12, 32, 80)]
    [DataRow(24, 16, 16, 72)]
    public async Task MinimumBudgetRunsReportAndMatchesActualReservation(int soap, int output, int session, int minimum)
    {
        using var h = new Harness();
        h.Options.Validate(true);
        h.Options.MaxSoapBytes = soap * MiB;
        h.Options.MaxOutputBytes = output * MiB;
        h.Options.MaxSessionBytes = session * MiB;
        h.Options.MaxAggregateSessionBytes = minimum * MiB - 1;
        Assert.Contains($"{minimum * MiB} bytes", Assert.ThrowsExactly<InvalidOperationException>(() => h.Options.Validate(true)).Message);
        h.Options.MaxAggregateSessionBytes++;
        h.Options.Validate(true);
        var run = await h.Execution.RunAsync("owner", (await h.Report()).Id, Harness.Inputs(), default);
        var retained = h.Sessions.Snapshot();
        using var slots = Slots(2);
        using (var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default, slots))
        {
            Assert.Contains("Page 1", lease.Session.Html);
            Assert.AreEqual((minimum - session) * MiB, h.Sessions.Snapshot().Bytes - retained.Bytes);
            var contender = h.Sessions.Reserve("other", lease.Session.Report);
            Assert.AreEqual("capacity", (await Assert.ThrowsExactlyAsync<PortalException>(() =>
                h.Sessions.AcquireAsync(contender.Token, "other", default, slots))).Code);
            Assert.AreEqual(0, contender.Active);
            Assert.AreEqual(1, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.IsTrue(h.Sessions.Cancel(contender.Token, "other"));
        }
        Assert.AreEqual(2, slots.GetStatistics()!.CurrentAvailablePermits);
        Assert.AreEqual(retained, h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task RetainedPagesChargeUtf16AndRespectBothExactBudgetBoundaries()
    {
        using var h = new Harness();
        var report = await h.Report();
        var source = h.Sessions.Reserve("owner", report);
        var baseBytes = source.Bytes;
        var ascii = new string('x', 1_048_576);
        var exact = baseBytes + 2L * ascii.Length;
        h.Options.MaxSessionBytes = exact;
        h.Sessions.SetPage(source, ascii, [], 1, 2);
        Assert.AreEqual((1, exact), h.Sessions.Snapshot());
        var pending = h.Sessions.Reserve("owner", report, source.Token);
        using (var lease = await h.Sessions.AcquireAsync(pending.Token, "owner", default))
        {
            var total = 2 * exact + h.Options.WorkingSpaceBytes;
            h.Options.MaxAggregateSessionBytes = total;
            foreach (var html in new[] { ascii, new string('漢', ascii.Length), string.Concat(Enumerable.Repeat("🍎", ascii.Length / 2)) })
            {
                h.Sessions.SetPage(pending, html, [], 2, 2);
                Assert.AreEqual((2, total), h.Sessions.Snapshot());
            }
            var revision = pending.Revision;
            h.Options.MaxAggregateSessionBytes--;
            Assert.AreEqual("limit", Assert.ThrowsExactly<PortalException>(() => h.Sessions.SetPage(pending, ascii, [], 1, 2)).Code);
            h.Options.MaxAggregateSessionBytes++;
            h.Options.MaxSessionBytes--;
            Assert.AreEqual("limit", Assert.ThrowsExactly<PortalException>(() => h.Sessions.SetPage(pending, ascii, [], 1, 2)).Code);
            Assert.AreEqual(revision, pending.Revision);
            Assert.AreEqual(2, pending.Page);
            Assert.AreEqual((2, total), h.Sessions.Snapshot());
        }
        h.Sessions.Commit(pending.Token, "owner");
        Assert.AreEqual((1, exact), h.Sessions.Snapshot());
        Assert.IsTrue(h.Sessions.Cancel(pending.Token, "owner"));
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task ReservationsChargeRetainedInputsAndBothSidesOfPageMappings()
    {
        using var h = new Harness();
        var report = await h.Report();
        var text = new string('a', 16_384);
        var input = new ParameterInput(new() { [text] = [text, null, ""] }, Changed: [text], Defaulted: [text]);
        var empty = h.Sessions.Reserve("other", report);
        var session = h.Sessions.Reserve("owner", report, input: input);
        var inputBytes = session.Bytes;
        Assert.IsTrue(inputBytes >= empty.Bytes + 4 * 2L * text.Length);
        h.Options.MaxSessionBytes = inputBytes - 1;
        Assert.AreEqual("limit", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("owner", report, input: input)).Code);
        var before = h.Sessions.Snapshot();
        var key = SessionStore.RandomToken();
        var toggle = new string('t', 256);
        var mappingBytes = 2 * 128L + 2L * (2 * key.Length + text.Length + toggle.Length);
        h.Options.MaxSessionBytes = inputBytes + mappingBytes + 2;
        h.Sessions.SetPage(session, "x", new() { [key] = text }, 1, 1, new() { [key] = toggle });
        Assert.AreEqual(before.Bytes + mappingBytes + 2, h.Sessions.Snapshot().Bytes);
        h.Sessions.SetPage(session, "x", [], 1, 1);
        Assert.AreEqual(before.Bytes + 2, h.Sessions.Snapshot().Bytes);
        h.Sessions.CancelOwner("owner");
        Assert.AreEqual((1, empty.Bytes), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task SmallReportFitsMinimumSessionAndAggregateBudget()
    {
        using var h = new Harness();
        Assert.AreEqual(32 * MiB, h.Options.MaxSessionBytes);
        h.Options.MaxSessionBytes = 65_536;
        h.Options.MaxAggregateSessionBytes = h.Options.MaxSessionBytes + h.Options.WorkingSpaceBytes - 1;
        Assert.Contains("MaxAggregateSessionBytes", Assert.ThrowsExactly<InvalidOperationException>(() => h.Options.Validate(true)).Message);
        h.Options.MaxAggregateSessionBytes++;
        h.Options.Validate(true);
        var run = await h.Execution.RunAsync("owner", (await h.Report()).Id, Harness.Inputs(), default);
        using var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default);
        Assert.Contains("Page 1", lease.Session.Html);
        Assert.IsInRange(4097, 65_536, lease.Session.Bytes);
        Assert.IsTrue(h.Sessions.Snapshot().Bytes <= h.Options.MaxAggregateSessionBytes);
    }

    [TestMethod]
    public async Task ChartWaitersUseOneSessionAndLeaveAllOtherExecutionSlotsAvailable()
    {
        using var h = new Harness(o => o.MaxStreams = 16);
        using var slots = Slots(8);
        var report = await h.Report("Expandable Groups");
        var input = new ParameterInput(new() { ["initiallyExpanded"] = ["false"], ["behavior"] = ["charts"] });
        var run = await h.Execution.RunAsync("owner", report.Id, input, default);
        var second = await h.Execution.RunAsync("other", report.Id, input, default);
        var before = h.Sessions.Snapshot();
        Task[] images;
        using (var holder = await h.Sessions.AcquireAsync(run.Token, "owner", default, slots))
        {
            // Each call runs synchronously to the contested gate, so all 16 waiters
            // are registered before we inspect either permits or working space.
            images = holder.Session.Streams.Keys.Select(async stream =>
            {
                using var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default, slots);
                var image = await h.Execution.StreamAsync(lease, stream);
                Assert.AreEqual("image/png", image.MimeType);
            }).ToArray();
            Assert.AreEqual(16, images.Length);
            foreach (var task in images)
            {
                Assert.IsFalse(task.IsCompleted);
            }
            Assert.AreEqual(7, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.AreEqual(0, slots.GetStatistics()!.CurrentQueuedCount);
            Assert.AreEqual(before.Bytes + h.Options.WorkingSpaceBytes, h.Sessions.Snapshot().Bytes);
            Assert.AreEqual("capacity", (await Assert.ThrowsExactlyAsync<PortalException>(() =>
                h.Sessions.AcquireAsync(run.Token, "owner", default, slots))).Code);
            using var other = await h.Sessions.AcquireAsync(second.Token, "other", default, slots);
            Assert.AreEqual("image/png", (await h.Execution.StreamAsync(other, other.Session.Streams.Keys.First())).MimeType);
        }
        await Task.WhenAll(images).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(before, h.Sessions.Snapshot());
        Assert.AreEqual(8, slots.GetStatistics()!.CurrentAvailablePermits);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationAtEitherGateReleasesEveryReference(bool revoke)
    {
        using var h = new Harness();
        using var slots = Slots(1);
        var report = await h.Report();
        var session = h.Sessions.Reserve("owner", report);
        var second = h.Sessions.Reserve("other", report);
        var baseline = h.Sessions.Snapshot();
        using (var occupied = slots.AttemptAcquire())
        using (var abort = new CancellationTokenSource())
        {
            var globalWait = h.Sessions.AcquireAsync(session.Token, "owner", abort.Token, slots);
            var sessionWait = h.Sessions.AcquireAsync(session.Token, "owner", abort.Token, slots);
            Assert.IsFalse(globalWait.IsCompleted);
            Assert.IsFalse(sessionWait.IsCompleted);
            Assert.AreEqual(1, slots.GetStatistics()!.CurrentQueuedCount);
            Assert.AreEqual("capacity", (await Assert.ThrowsExactlyAsync<PortalException>(() =>
                h.Sessions.AcquireAsync(second.Token, "other", default, slots))).Code);
            Assert.AreEqual(0, second.Active);
            Assert.AreEqual(baseline, h.Sessions.Snapshot());
            if (revoke) { h.Sessions.Cancel(session.Token, "owner"); }
            else { abort.Cancel(); }
            await Assert.ThrowsAsync<OperationCanceledException>(() => globalWait);
            await Assert.ThrowsAsync<OperationCanceledException>(() => sessionWait);
            Assert.AreEqual(0, session.Active);
            Assert.AreEqual(0, slots.GetStatistics()!.CurrentQueuedCount);
        }
        var remaining = revoke ? second : session;
        using (var next = await h.Sessions.AcquireAsync(remaining.Token, remaining.Owner, default, slots, waitForSession: false))
        {
            Assert.AreEqual(0, slots.GetStatistics()!.CurrentAvailablePermits);
        }
        Assert.AreEqual(1, slots.GetStatistics()!.CurrentAvailablePermits);
        h.Sessions.CancelOwner("owner");
        h.Sessions.CancelOwner("other");
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task StreamAndInfoWaitBeforeAdmissionAndReleaseCapacityAfterSoapFailure()
    {
        await using var f = new PortalFactory();
        using var user = await f.Login();
        var run = await user.Run();
        var store = f.Services.GetRequiredService<SessionStore>();
        var slots = f.Services.GetRequiredService<ConcurrencyLimiter>();
        var before = store.Snapshot();
        var owner = AuthenticationTests.Tenant + ":00000000-0000-0000-0000-000000000011";
        Task<HttpResponseMessage> stream, info;
        using (var page = await store.AcquireAsync(run.Token, owner, default))
        {
            f.Mock.FailOperation = "RenderStream";
            f.Mock.Failure = MockFailure.WrongMime;
            stream = user.Http.GetAsync($"/api/executions/{run.Token}/streams/{page.Session.Streams.Keys.First()}");
            info = user.Http.GetAsync($"/api/executions/{run.Token}/info");
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                store.Snapshot(); // Synchronize with the store's reference increments.
                return page.Session.Active == 3;
            }, TimeSpan.FromSeconds(5)), "Both MVC requests must reach the held session gate.");
            Assert.AreEqual(8, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.AreEqual(HttpStatusCode.OK, (await user.Http.GetAsync("/api/catalog")).StatusCode);
        }
        Assert.AreEqual(HttpStatusCode.BadGateway, (await stream).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await info).StatusCode);
        Assert.AreEqual(before, store.Snapshot());
        Assert.AreEqual(8, slots.GetStatistics()!.CurrentAvailablePermits);
    }

    [TestMethod]
    public async Task GlobalExhaustionPreservesDeadlineAndCancellationRoutes()
    {
        await using var f = new PortalFactory(new() { ["Portal:MaxConcurrentSoap"] = "1", ["Portal:RequestSeconds"] = "2" });
        using var user = await f.Login();
        var run = await user.Run();
        var slots = f.Services.GetRequiredService<ConcurrencyLimiter>();
        using (var occupied = slots.AttemptAcquire())
        {
            Assert.AreEqual(HttpStatusCode.TooManyRequests, (await user.Http.GetAsync("/api/catalog")).StatusCode);
            Assert.AreEqual(HttpStatusCode.GatewayTimeout, (await user.Http.GetAsync($"/api/executions/{run.Token}/info")).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await user.Post($"/api/executions/{run.Token}/replacement/CANCEL/", new { })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NoContent, (await user.Post($"/api/executions/{run.Token}/CANCEL/", new { })).StatusCode);
        }
        Assert.AreEqual((0, 0L), f.Services.GetRequiredService<SessionStore>().Snapshot());
        Assert.AreEqual(1, slots.GetStatistics()!.CurrentAvailablePermits);
        Assert.AreEqual(HttpStatusCode.OK, (await user.Http.GetAsync("/api/catalog")).StatusCode);
    }

    private static PortalFactory WithShorterSessionDeadline() =>
        new(new() { ["Portal:RequestSeconds"] = "3" }, configureServices: services =>
            services.AddSingleton(provider =>
            {
                // Force the standalone timer to win if an HTTP caller accidentally arms it.
                var options = provider.GetRequiredService<IConfiguration>().GetSection("Portal").Get<PortalOptions>()!;
                options.RequestSeconds = 1;
                return new SessionStore(options, provider.GetRequiredService<TimeProvider>());
            }));

    [TestMethod]
    public async Task FirstRenderReportsTheRequestDeadline()
    {
        await using var f = WithShorterSessionDeadline();
        using var user = await f.Login();
        var id = await user.Id();
        var render = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Mock.TargetResponseGates["Render|(execution)"] = render.Task;
        try
        {
            using var response = await user.Post($"/api/reports/{id}/run", Harness.Inputs());
            Assert.AreEqual(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.IsTrue(f.Mock.Calls.ContainsKey("Render|(execution)"));
            Assert.AreEqual("timeout", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        finally { render.TrySetResult(); }
    }

    [TestMethod]
    [DataRow("Viewer")]
    [DataRow("Report")]
    public async Task LegacyPageWaitingForSessionReportsTheRequestDeadline(string page)
    {
        await using var f = WithShorterSessionDeadline();
        using var user = await f.Login();
        var run = await user.Run();
        var owner = AuthenticationTests.Tenant + ":00000000-0000-0000-0000-000000000011";
        using var holder = await f.Services.GetRequiredService<SessionStore>().AcquireAsync(run.Token, owner, default);
        var path = page == "Viewer" ? $"/Viewer?token={run.Token}" : $"/Report?id={holder.Session.Report.Id}&token={run.Token}";
        using var response = await user.Http.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    [TestMethod]
    [DataRow("utf-8")]
    [DataRow("utf-16")]
    public async Task SessionCancelReleasesCapacityDuringJsonWrite(string charset)
    {
        using var writer = new BlockedInfoWriter();
        await using var f = new PortalFactory(new() { ["Portal:MaxConcurrentSoap"] = "1" },
            configureServices: services => services.Configure<MvcOptions>(o => o.Filters.Add(writer)));
        using var user = await f.Login();
        var run = await user.Run();
        var store = f.Services.GetRequiredService<SessionStore>();
        var slots = f.Services.GetRequiredService<ConcurrencyLimiter>();
        user.Http.DefaultRequestHeaders.Accept.ParseAdd("text/json");
        user.Http.DefaultRequestHeaders.AcceptCharset.ParseAdd(charset);
        using var page = await user.Post($"/api/executions/{run.Token}/page/2", new { });
        Assert.AreEqual("text/json", page.Content.Headers.ContentType!.MediaType);
        Assert.AreEqual(charset, page.Content.Headers.ContentType.CharSet);
        Assert.AreEqual(2, (await page.Content.ReadFromJsonAsync<PageResult>())!.Page);

        var retained = store.Snapshot().Bytes;
        var response = user.Http.GetAsync($"/api/executions/{run.Token}/info");
        try
        {
            await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(0, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.AreEqual(retained + f.Services.GetRequiredService<PortalOptions>().WorkingSpaceBytes, store.Snapshot().Bytes);
            using var cancel = await user.Post($"/api/executions/{run.Token}/cancel", new { });
            Assert.AreEqual(HttpStatusCode.NoContent, cancel.StatusCode);
            using var result = await response.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(HttpStatusCode.Conflict, result.StatusCode);
            Assert.AreEqual("cancelled", (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.AreEqual((0, 0L), store.Snapshot());
            Assert.AreEqual(1, slots.GetStatistics()!.CurrentAvailablePermits);
        }
        finally { writer.Release.TrySetResult(); }
    }

    private sealed class BlockedInfoWriter : MemoryStream, IAsyncResultFilter
    {
        private Stream _original = null!;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
        {
            if (context.RouteData.Values["action"] as string != "Info") { await next(); return; }
            var response = context.HttpContext.Response;
            // The formatter and the outer error middleware must share one response writer.
            _original = response.Body;
            response.Body = this;
            await next();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return Entered.TrySetResult()
                ? new(Release.Task.WaitAsync(cancellationToken))
                : _original.WriteAsync(buffer, cancellationToken);
        }
    }

    private static ConcurrencyLimiter Slots(int count) => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = count, QueueLimit = count, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });
}
