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

public sealed class SessionAdmissionTests
{
    private const int MiB = 1024 * 1024;

    [Theory]
    [InlineData(24, 16, 32, 88)]
    [InlineData(20, 16, 32, 84)]
    [InlineData(24, 12, 32, 80)]
    [InlineData(24, 16, 16, 72)]
    public async Task MinimumBudgetRunsReportAndMatchesActualReservation(int soap, int output, int session, int minimum)
    {
        using var h = new Harness();
        h.Options.Validate(true);
        h.Options.MaxSoapBytes = soap * MiB;
        h.Options.MaxOutputBytes = output * MiB;
        h.Options.MaxSessionBytes = session * MiB;
        h.Options.MaxAggregateSessionBytes = minimum * MiB - 1;
        Assert.Contains($"{minimum * MiB} bytes", Assert.Throws<InvalidOperationException>(() => h.Options.Validate(true)).Message);
        h.Options.MaxAggregateSessionBytes++;
        h.Options.Validate(true);
        var run = await h.Execution.RunAsync("owner", (await h.Report()).Id, Harness.Inputs(), default);
        var retained = h.Sessions.Snapshot();
        using var slots = Slots(2);
        using (var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default, slots))
        {
            Assert.Contains("Page 1", lease.Session.Html);
            Assert.Equal((minimum - session) * MiB, h.Sessions.Snapshot().Bytes - retained.Bytes);
            var contender = h.Sessions.Reserve("other", lease.Session.Report);
            Assert.Equal("capacity", (await Assert.ThrowsAsync<PortalException>(() =>
                h.Sessions.AcquireAsync(contender.Token, "other", default, slots))).Code);
            Assert.Equal(0, contender.Active);
            Assert.Equal(1, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.True(h.Sessions.Cancel(contender.Token, "other"));
        }
        Assert.Equal(2, slots.GetStatistics()!.CurrentAvailablePermits);
        Assert.Equal(retained, h.Sessions.Snapshot());
    }

    [Fact]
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
        Assert.Equal((1, exact), h.Sessions.Snapshot());
        var pending = h.Sessions.Reserve("owner", report, source.Token);
        using (var lease = await h.Sessions.AcquireAsync(pending.Token, "owner", default))
        {
            var total = 2 * exact + h.Options.WorkingSpaceBytes;
            h.Options.MaxAggregateSessionBytes = total;
            foreach (var html in new[] { ascii, new string('漢', ascii.Length), string.Concat(Enumerable.Repeat("🍎", ascii.Length / 2)) })
            {
                h.Sessions.SetPage(pending, html, [], 2, 2);
                Assert.Equal((2, total), h.Sessions.Snapshot());
            }
            var revision = pending.Revision;
            h.Options.MaxAggregateSessionBytes--;
            Assert.Equal("limit", Assert.Throws<PortalException>(() => h.Sessions.SetPage(pending, ascii, [], 1, 2)).Code);
            h.Options.MaxAggregateSessionBytes++;
            h.Options.MaxSessionBytes--;
            Assert.Equal("limit", Assert.Throws<PortalException>(() => h.Sessions.SetPage(pending, ascii, [], 1, 2)).Code);
            Assert.Equal(revision, pending.Revision);
            Assert.Equal(2, pending.Page);
            Assert.Equal((2, total), h.Sessions.Snapshot());
        }
        h.Sessions.Commit(pending.Token, "owner");
        Assert.Equal((1, exact), h.Sessions.Snapshot());
        Assert.True(h.Sessions.Cancel(pending.Token, "owner"));
        Assert.Equal((0, 0L), h.Sessions.Snapshot());
    }

    [Fact]
    public async Task ReservationsChargeRetainedInputsAndBothSidesOfPageMappings()
    {
        using var h = new Harness();
        var report = await h.Report();
        var text = new string('a', 16_384);
        var input = new ParameterInput(new() { [text] = [text, null, ""] }, Changed: [text], Defaulted: [text]);
        var empty = h.Sessions.Reserve("other", report);
        var session = h.Sessions.Reserve("owner", report, input: input);
        var inputBytes = session.Bytes;
        Assert.True(inputBytes >= empty.Bytes + 4 * 2L * text.Length);
        h.Options.MaxSessionBytes = inputBytes - 1;
        Assert.Equal("limit", Assert.Throws<PortalException>(() => h.Sessions.Reserve("owner", report, input: input)).Code);
        var before = h.Sessions.Snapshot();
        var key = SessionStore.RandomToken();
        var toggle = new string('t', 256);
        var mappingBytes = 2 * 128L + 2L * (2 * key.Length + text.Length + toggle.Length);
        h.Options.MaxSessionBytes = inputBytes + mappingBytes + 2;
        h.Sessions.SetPage(session, "x", new() { [key] = text }, 1, 1, new() { [key] = toggle });
        Assert.Equal(before.Bytes + mappingBytes + 2, h.Sessions.Snapshot().Bytes);
        h.Sessions.SetPage(session, "x", [], 1, 1);
        Assert.Equal(before.Bytes + 2, h.Sessions.Snapshot().Bytes);
        h.Sessions.CancelOwner("owner");
        Assert.Equal((1, empty.Bytes), h.Sessions.Snapshot());
    }

    [Fact]
    public async Task SmallReportFitsMinimumSessionAndAggregateBudget()
    {
        using var h = new Harness();
        Assert.Equal(32 * MiB, h.Options.MaxSessionBytes);
        h.Options.MaxSessionBytes = 65_536;
        h.Options.MaxAggregateSessionBytes = h.Options.MaxSessionBytes + h.Options.WorkingSpaceBytes - 1;
        Assert.Contains("MaxAggregateSessionBytes", Assert.Throws<InvalidOperationException>(() => h.Options.Validate(true)).Message);
        h.Options.MaxAggregateSessionBytes++;
        h.Options.Validate(true);
        var run = await h.Execution.RunAsync("owner", (await h.Report()).Id, Harness.Inputs(), default);
        using var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default);
        Assert.Contains("Page 1", lease.Session.Html);
        Assert.InRange(lease.Session.Bytes, 4097, 65_536);
        Assert.True(h.Sessions.Snapshot().Bytes <= h.Options.MaxAggregateSessionBytes);
    }

    [Fact]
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
                Assert.Equal("image/png", image.MimeType);
            }).ToArray();
            Assert.Equal(16, images.Length);
            Assert.All(images, task => Assert.False(task.IsCompleted));
            Assert.Equal(7, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.Equal(0, slots.GetStatistics()!.CurrentQueuedCount);
            Assert.Equal(before.Bytes + h.Options.WorkingSpaceBytes, h.Sessions.Snapshot().Bytes);
            Assert.Equal("capacity", (await Assert.ThrowsAsync<PortalException>(() =>
                h.Sessions.AcquireAsync(run.Token, "owner", default, slots))).Code);
            using var other = await h.Sessions.AcquireAsync(second.Token, "other", default, slots);
            Assert.Equal("image/png", (await h.Execution.StreamAsync(other, other.Session.Streams.Keys.First())).MimeType);
        }
        await Task.WhenAll(images).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(before, h.Sessions.Snapshot());
        Assert.Equal(8, slots.GetStatistics()!.CurrentAvailablePermits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
            Assert.False(globalWait.IsCompleted);
            Assert.False(sessionWait.IsCompleted);
            Assert.Equal(1, slots.GetStatistics()!.CurrentQueuedCount);
            Assert.Equal("capacity", (await Assert.ThrowsAsync<PortalException>(() =>
                h.Sessions.AcquireAsync(second.Token, "other", default, slots))).Code);
            Assert.Equal(0, second.Active);
            Assert.Equal(baseline, h.Sessions.Snapshot());
            if (revoke) { h.Sessions.Cancel(session.Token, "owner"); }
            else { abort.Cancel(); }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => globalWait);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sessionWait);
            Assert.Equal(0, session.Active);
            Assert.Equal(0, slots.GetStatistics()!.CurrentQueuedCount);
        }
        var remaining = revoke ? second : session;
        using (var next = await h.Sessions.AcquireAsync(remaining.Token, remaining.Owner, default, slots, waitForSession: false))
        {
            Assert.Equal(0, slots.GetStatistics()!.CurrentAvailablePermits);
        }
        Assert.Equal(1, slots.GetStatistics()!.CurrentAvailablePermits);
        h.Sessions.CancelOwner("owner");
        h.Sessions.CancelOwner("other");
        Assert.Equal((0, 0L), h.Sessions.Snapshot());
    }

    [Fact]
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
            Assert.True(SpinWait.SpinUntil(() =>
            {
                store.Snapshot(); // Synchronize with the store's reference increments.
                return page.Session.Active == 3;
            }, TimeSpan.FromSeconds(5)), "Both MVC requests must reach the held session gate.");
            Assert.Equal(8, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.Equal(HttpStatusCode.OK, (await user.Http.GetAsync("/api/catalog")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadGateway, (await stream).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await info).StatusCode);
        Assert.Equal(before, store.Snapshot());
        Assert.Equal(8, slots.GetStatistics()!.CurrentAvailablePermits);
    }

    [Fact]
    public async Task GlobalExhaustionPreservesDeadlineAndCancellationRoutes()
    {
        await using var f = new PortalFactory(new() { ["Portal:MaxConcurrentSoap"] = "1", ["Portal:RequestSeconds"] = "2" });
        using var user = await f.Login();
        var run = await user.Run();
        var slots = f.Services.GetRequiredService<ConcurrencyLimiter>();
        using (var occupied = slots.AttemptAcquire())
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, (await user.Http.GetAsync("/api/catalog")).StatusCode);
            Assert.Equal(HttpStatusCode.GatewayTimeout, (await user.Http.GetAsync($"/api/executions/{run.Token}/info")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await user.Post($"/api/executions/{run.Token}/replacement/CANCEL/", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await user.Post($"/api/executions/{run.Token}/CANCEL/", new { })).StatusCode);
        }
        Assert.Equal((0, 0L), f.Services.GetRequiredService<SessionStore>().Snapshot());
        Assert.Equal(1, slots.GetStatistics()!.CurrentAvailablePermits);
        Assert.Equal(HttpStatusCode.OK, (await user.Http.GetAsync("/api/catalog")).StatusCode);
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

    [Fact]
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
            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.True(f.Mock.Calls.ContainsKey("Render|(execution)"));
            Assert.Equal("timeout", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        finally { render.TrySetResult(); }
    }

    [Theory]
    [InlineData("Viewer")]
    [InlineData("Report")]
    public async Task LegacyPageWaitingForSessionReportsTheRequestDeadline(string page)
    {
        await using var f = WithShorterSessionDeadline();
        using var user = await f.Login();
        var run = await user.Run();
        var owner = AuthenticationTests.Tenant + ":00000000-0000-0000-0000-000000000011";
        using var holder = await f.Services.GetRequiredService<SessionStore>().AcquireAsync(run.Token, owner, default);
        var path = page == "Viewer" ? $"/Viewer?token={run.Token}" : $"/Report?id={holder.Session.Report.Id}&token={run.Token}";
        using var response = await user.Http.GetAsync(path);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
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
        Assert.Equal("text/json", page.Content.Headers.ContentType!.MediaType);
        Assert.Equal(charset, page.Content.Headers.ContentType.CharSet);
        Assert.Equal(2, (await page.Content.ReadFromJsonAsync<PageResult>())!.Page);

        var retained = store.Snapshot().Bytes;
        var response = user.Http.GetAsync($"/api/executions/{run.Token}/info");
        try
        {
            await writer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, slots.GetStatistics()!.CurrentAvailablePermits);
            Assert.Equal(retained + f.Services.GetRequiredService<PortalOptions>().WorkingSpaceBytes, store.Snapshot().Bytes);
            using var cancel = await user.Post($"/api/executions/{run.Token}/cancel", new { });
            Assert.Equal(HttpStatusCode.NoContent, cancel.StatusCode);
            using var result = await response.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
            Assert.Equal("cancelled", (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Equal((0, 0L), store.Snapshot());
            Assert.Equal(1, slots.GetStatistics()!.CurrentAvailablePermits);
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
