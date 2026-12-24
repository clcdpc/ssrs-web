using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using SsrsPortal.Controllers;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Services;
using SsrsPortal.Soap;
namespace SsrsPortal.Tests;

[TestClass]
public sealed class ExecutionTests
{
    [TestMethod]
    [DataRow("/api/executions/{token}/viewer")]
    [DataRow("/API/Executions/{token}/ViEwEr")]
    [DataRow("/api/EXECUTIONS/{token}/VIEWER/")]
    public async Task ViewerPolicyUsesMatchedRouteForAllCasingVariants(string route)
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run();
        using var response = await user.Http.GetAsync(route.Replace("{token}", run.Token, StringComparison.Ordinal));
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("SAMEORIGIN", response.Headers.GetValues("X-Frame-Options").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'none'", csp); Assert.Contains("sandbox allow-same-origin", csp); Assert.Contains("frame-ancestors 'self'", csp);
    }

    [TestMethod]
    [DataRow("/unrelated/viewer")]
    [DataRow("/api/reports/x/viewer")]
    [DataRow("/api/executions/x/streams/viewer")]
    [DataRow("/Viewer")]
    public async Task NonViewerRoutesKeepPortalFrameAndScriptPolicy(string route)
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        using var response = await user.Http.GetAsync(route);
        Assert.AreEqual("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", csp); Assert.Contains("frame-ancestors 'none'", csp); Assert.DoesNotContain("sandbox", csp);
    }

    [TestMethod]
    public async Task TwoUsersSameReportHaveDistinctExecutionsAndNoCrossUserPageStreamExportAccess()
    {
        await using var f = new PortalFactory(); using var one = await f.Login(); using var two = await f.Login("staff-two");
        var both = await Task.WhenAll(one.Run(), two.Run()); var first = both[0]; var second = both[1];
        Assert.AreNotEqual(first.Token, second.Token);
        var loads = f.Mock.Observations.Where(o => o.Operation == "LoadReport").ToArray(); Assert.AreEqual(2, loads.Length);
        var html1 = await one.Http.GetStringAsync("/api/executions/" + first.Token + "/viewer");
        var html2 = await two.Http.GetStringAsync("/api/executions/" + second.Token + "/viewer");
        Assert.AreNotEqual(html1, html2); Assert.DoesNotContain("synthetic-execution", html1);
        foreach (var route in new[] { "/info", "/viewer", "/exports/pdf", "/streams/" + StreamTokens(html1).First() })
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await two.Http.GetAsync("/api/executions/" + first.Token + route)).StatusCode);
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await two.Post("/api/executions/" + first.Token + "/page/2", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await two.Post("/api/executions/" + first.Token + "/cancel", new { })).StatusCode);
        await Task.WhenAll(one.Post("/api/executions/" + first.Token + "/page/2", new { }), two.Post("/api/executions/" + second.Token + "/page/2", new { }));
        Assert.Contains("Page 2", await one.Http.GetStringAsync("/api/executions/" + first.Token + "/viewer"));
        Assert.Contains("Page 2", await two.Http.GetStringAsync("/api/executions/" + second.Token + "/viewer"));
        Assert.AreNotEqual(await one.Http.GetStringAsync("/api/executions/" + first.Token + "/exports/csv"), await two.Http.GetStringAsync("/api/executions/" + second.Token + "/exports/csv"));
        Assert.AreEqual(2, f.Mock.Observations.Where(o => o.Operation == "Render").Select(o => o.ExecutionId).Distinct().Count());
    }

    [TestMethod]
    public async Task TwoPageViewerHasNarrowCspAndTwoAuthenticatedNonemptyOpaqueStreams()
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run("Holds Link");
        Assert.AreEqual(2, run.Pages); var response = await user.Http.GetAsync("/api/executions/" + run.Token + "/viewer");
        var html = await response.Content.ReadAsStringAsync(); Assert.Contains("Page 1", html); Assert.Contains("Synthetic subreport details", html);
        Assert.DoesNotContain("<script", html); Assert.DoesNotContain("onclick", html); Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("https://synthetic", html); Assert.DoesNotContain("untrusted", html); Assert.DoesNotContain("<iframe", html);
        Assert.Contains("script-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("sandbox allow-same-origin", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.AreEqual("no-store", response.Headers.CacheControl!.ToString());
        var streams = StreamTokens(html); Assert.AreEqual(2, streams.Length);
        var mimes = new List<string>();
        foreach (var stream in streams)
        {
            using var asset = await user.Http.GetAsync("/api/executions/" + run.Token + "/streams/" + stream);
            Assert.AreEqual(HttpStatusCode.OK, asset.StatusCode); Assert.IsNotEmpty(await asset.Content.ReadAsByteArrayAsync()); mimes.Add(asset.Content.Headers.ContentType!.MediaType!);
            if (asset.Content.Headers.ContentType.MediaType == "text/css")
            {
                Assert.DoesNotContain("url(", await asset.Content.ReadAsStringAsync()); Assert.DoesNotContain("behavior", await asset.Content.ReadAsStringAsync());
            }
        }
        Assert.Contains("image/png", mimes); Assert.Contains("text/css", mimes);
        var streamHeaders = f.Mock.Observations.Where(o => o.Operation == "RenderStream").Select(o => o.ExecutionId).Distinct().ToArray(); Assert.ContainsSingle(streamHeaders);
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/api/executions/" + run.Token + "/streams/chart")).StatusCode);
        var page2 = await user.Post("/api/executions/" + run.Token + "/page/2", new { }); page2.EnsureSuccessStatusCode();
        Assert.Contains("Page 2", await user.Http.GetStringAsync("/api/executions/" + run.Token + "/viewer"));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Post("/api/executions/" + run.Token + "/page/3", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await user.Post("/api/executions/" + run.Token + "/toggle/anything", new { })).StatusCode);
        var legacy = await user.Http.GetAsync("/Viewer?token=" + run.Token);
        Assert.AreEqual(HttpStatusCode.Redirect, legacy.StatusCode);
        var shell = await user.Http.GetStringAsync(legacy.Headers.Location);
        Assert.Contains("sandbox=\"allow-same-origin\"", shell);
        Assert.DoesNotContain("Expand/collapse", shell); Assert.DoesNotContain("unavailable in this version", shell);
    }

    [TestMethod]
    public async Task UnknownPageCountRemainsUnknownWhileNextPageWorks()
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); f.Mock.UnknownPageCount = true;
        var run = await user.Run(); Assert.IsNull(run.Pages);
        var response = await user.Post("/api/executions/" + run.Token + "/page/2", new { }); response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<PageResult>())!; Assert.AreEqual(2, result.Page); Assert.IsNull(result.Pages);
        Assert.DoesNotContain(o => o.Operation == "Render" && o.Request.Descendants(SoapTransport.Execution + "Format").Any(x => x.Value == "PDF"), f.Mock.Observations);
    }

    [TestMethod]
    [DataRow(MockFailure.Empty, "empty")]
    [DataRow(MockFailure.WrongMime, "resource")]
    [DataRow(MockFailure.Fault, "service")]
    public async Task ResourceFailuresRemainBoundedAndSafe(MockFailure failure, string code)
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run();
        var html = await user.Http.GetStringAsync("/api/executions/" + run.Token + "/viewer");
        f.Mock.Failure = failure; f.Mock.FailOperation = "RenderStream";
        var response = await user.Http.GetAsync("/api/executions/" + run.Token + "/streams/" + StreamTokens(html).First());
        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(); Assert.Contains(code, text); Assert.DoesNotContain("private", text);
    }

    [TestMethod]
    [DataRow("pdf", "application/pdf")]
    [DataRow("xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [DataRow("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [DataRow("csv", "text/csv")]
    public async Task ExportHasCorrectMimeBytesDispositionAndSecurityHeaders(string format, string mime)
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run();
        var response = await user.Http.GetAsync("/api/executions/" + run.Token + "/exports/" + format);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode); Assert.AreEqual(mime, response.Content.Headers.ContentType!.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync(); Assert.IsNotEmpty(bytes);
        Assert.AreEqual(bytes.Length, response.Content.Headers.ContentLength); Assert.AreEqual("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.EndsWith("." + format, response.Content.Headers.ContentDisposition.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName!.Trim('"'));
        Assert.AreEqual("no-store", response.Headers.CacheControl!.ToString()); Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        if (format == "pdf")
        {
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(bytes));
        }
        if (format is "xlsx" or "docx")
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes)); Assert.IsNotEmpty(zip.Entries);
        }
    }

    [TestMethod]
    [DataRow(MockFailure.Empty, "empty")]
    [DataRow(MockFailure.LargeOutput, "limit")]
    [DataRow(MockFailure.WrongMime, "format")]
    [DataRow(MockFailure.Fault, "service")]
    public async Task ExportEmptyOversizedWrongMimeAndFaultReturnSafeErrors(MockFailure failure, string code)
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run();
        f.Mock.FailOperation = "Render"; f.Mock.Failure = failure;
        foreach (var format in new[] { "pdf", "xlsx", "docx", "csv" })
        {
            var response = await user.Http.GetAsync("/api/executions/" + run.Token + "/exports/" + format);
            Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode); var message = await response.Content.ReadAsStringAsync();
            Assert.Contains("\"code\":\"" + code + "\"", message); Assert.DoesNotContain("private", message); Assert.DoesNotContain("faultstring", message);
            Assert.IsNull(response.Content.Headers.ContentDisposition);
        }
        // HTML5 has its own MIME policy and must also release a failed initial-render reservation.
        var html = await user.Post("/api/reports/" + await user.Id() + "/run", Harness.Inputs());
        Assert.AreEqual(HttpStatusCode.BadGateway, html.StatusCode);
        Assert.Contains("\"code\":\"" + (failure == MockFailure.WrongMime ? "resource" : code) + "\"", await html.Content.ReadAsStringAsync());
        Assert.AreEqual(1, f.Services.GetRequiredService<SessionStore>().Snapshot().Count);
        f.Mock.Failure = MockFailure.None;
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Http.GetAsync("/api/executions/" + run.Token + "/exports/HTML5")).StatusCode);
    }

    [TestMethod]
    public async Task SessionCancelInterruptsExportAndReleasesAllCapacity()
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run();
        f.Mock.FailOperation = "Render"; f.Mock.Failure = MockFailure.Slow; f.Mock.DelayMilliseconds = 10000;
        var export = user.Http.GetAsync("/api/executions/" + run.Token + "/exports/pdf");
        await WaitUntil(() => f.Mock.ActiveCalls > 0);
        Assert.AreEqual(HttpStatusCode.NoContent, (await user.Post("/api/executions/" + run.Token + "/cancel", new { })).StatusCode);
        var response = await export; Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        Assert.AreEqual(0, f.Mock.ActiveCalls); Assert.AreEqual((0, 0L), f.Services.GetRequiredService<SessionStore>().Snapshot());
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/api/executions/" + run.Token + "/viewer")).StatusCode);
    }

    [TestMethod]
    public async Task AbortedExportDoesNotCorruptExecutionAndFailedRunReservationIsRemoved()
    {
        using var h = new Harness(); var report = await h.Report(); var run = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        h.Mock.Failure = MockFailure.Slow; h.Mock.FailOperation = "Render";
        using (var abort = new CancellationTokenSource(50))
        {
            using var lease = await h.Sessions.AcquireAsync(run.Token, "owner", abort.Token);
            await Assert.ThrowsAsync<OperationCanceledException>(() => h.Execution.ExportAsync(lease, OutputFormat.All["pdf"]));
        }
        h.Mock.Failure = MockFailure.None;
        using (var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default))
        {
            Assert.AreEqual(2, (await h.Execution.PageAsync(lease, 2)).Page);
        }
        h.Sessions.Cancel(run.Token, "owner");
        h.Mock.Failure = MockFailure.Fault; h.Mock.FailOperation = "LoadReport";
        await Assert.ThrowsExactlyAsync<PortalException>(() => h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default));
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task SameSessionConcurrentPagesAndExportsSerializeState()
    {
        using var h = new Harness(); var report = await h.Report(); var run = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        h.Mock.ResetConcurrencyPeak();
        h.Mock.Failure = MockFailure.Slow; h.Mock.FailOperation = "Render"; h.Mock.DelayMilliseconds = 30;
        var tasks = Enumerable.Range(0, 6).Select(async i =>
        {
            using var lease = await h.Sessions.AcquireAsync(run.Token, "owner", default);
            if (i % 2 == 0)
            {
                await h.Execution.PageAsync(lease, i == 0 ? 1 : 2);
            }
            else
            {
                Assert.IsNotEmpty((await h.Execution.ExportAsync(lease, OutputFormat.All["csv"])).Bytes);
            }
        });
        await Task.WhenAll(tasks);
        using var final = await h.Sessions.AcquireAsync(run.Token, "owner", default);
        Assert.AreEqual(2, final.Session.Page); Assert.Contains("Page 2", final.Session.Html); Assert.AreEqual(2, final.Session.Streams.Count);
        Assert.AreEqual(1, h.Mock.MaxActiveCalls);
        Assert.ContainsSingle(h.Mock.Observations.Where(o => o.Operation == "Render").Select(o => o.ExecutionId).Distinct());
    }

    [TestMethod]
    public async Task ExpiryPerUserCountsAndAggregateSizeAreBounded()
    {
        using var h = new Harness(); var report = await h.Report(); h.Options.MaxSessionsPerUser = 1;
        var s = h.Sessions.Reserve("one", report);
        Assert.AreEqual("capacity", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("one", report)).Code);
        var two = h.Sessions.Reserve("two", report); Assert.AreNotEqual(s.Token, two.Token);
        h.Clock.Advance(TimeSpan.FromMinutes(16)); Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
        await Assert.ThrowsExactlyAsync<PortalException>(() => h.Sessions.AcquireAsync(s.Token, "one", default));
        var fresh = h.Sessions.Reserve("one", report); h.Options.MaxSessionBytes = 4096;
        Assert.AreEqual("limit", Assert.ThrowsExactly<PortalException>(() => h.Sessions.SetPage(fresh, "excess", [], 1, 2)).Code);
        h.Options.MaxAggregateSessionBytes = 4096;
        Assert.AreEqual("capacity", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Sessions.AcquireAsync(fresh.Token, "one", default))).Code);
        h.Sessions.Cancel(fresh.Token, "one"); Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task WholeParameterRequestDeadlineIsBoundedAndMalformedInputDoesNotReflectValues()
    {
        await using var f = new PortalFactory(new() { ["Portal:RequestSeconds"] = "1" }); using var user = await f.Login(); var id = await user.Id();
        f.Mock.Failure = MockFailure.Slow; f.Mock.FailOperation = "GetItemParameters"; f.Mock.DelayMilliseconds = 400;
        // An uninitialized cascade requires another metadata wave; an explicit []
        // now correctly remains cleared and no longer triggers that extra call.
        var input = Harness.Inputs(); input.Values!.Remove("collections");
        var response = await user.Post("/api/reports/" + id + "/parameters", input);
        Assert.AreEqual(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Contains("timeout", await response.Content.ReadAsStringAsync());
        f.Mock.Failure = MockFailure.None;
        var malformed = await user.Post("/api/reports/" + id + "/parameters", new { values = new { note = "SENSITIVE_RAW_INPUT" } });
        Assert.AreEqual(HttpStatusCode.BadRequest, malformed.StatusCode); Assert.DoesNotContain("SENSITIVE_RAW_INPUT", await malformed.Content.ReadAsStringAsync());
    }

    [TestMethod]
    [DataRow("../../evil\r\nX-Hack: yes", "evilX-Hack yes")]
    [DataRow("???/", "report")]
    public void ExportFilenameRemovesPathsHeaderInjectionAndUnsupportedCharacters(string name, string expected) => Assert.AreEqual(expected, ReportsController.SafeFilename(name));

    private static string[] StreamTokens(string html) => Regex.Matches(html, @"/streams/([0-9a-f]{64})").Select(m => m.Groups[1].Value).Distinct().ToArray();
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
            {
                return;
            }
            await Task.Delay(10);
        }
        Assert.Fail("The expected asynchronous mock request did not start.");
    }
}
