using System.Net;
using System.Text;
using System.Xml.Linq;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Soap;
namespace SsrsPortal.Tests;

[TestClass]
public sealed class SoapTests
{
    [TestMethod]
    public async Task LiteralMicrosoftWireFixturesParseNamedOutputsChoicesDependenciesAndNilDefaults()
    {
        var handler = new LiteralHandler(); using var http = new HttpClient(handler);
        using var h = new Harness();
        using var transport = new SoapTransport(http, h.Options, h.Logger);
        var soap = new SsrsClient(transport, h.Options);
        Assert.IsTrue(await soap.VisibleFolderAsync("/Training", default));
        Assert.AreEqual("Example", (await soap.ListAsync("/Training", default)).Single().Name);
        var parameters = await soap.ParametersAsync("/Training/Example", [new("applyFilter", "false"), new("hiddenNote", null)], true, default);
        Assert.AreSequenceEqual(new[] { "library", "applyFilter", "hiddenNote" }, parameters.Select(p => p.Name));
        Assert.AreEqual("Integer", parameters[0].Type); Assert.IsTrue(parameters[0].MultiValue); Assert.IsTrue(parameters[0].QueryDefault);
        Assert.AreEqual("Synthetic library", parameters[0].Options.Single().Label); Assert.AreEqual("2", parameters[0].Defaults.Single());
        Assert.AreEqual("HasOutstandingDependencies", parameters[1].State); Assert.AreEqual("library", parameters[1].Dependencies.Single());
        Assert.AreEqual("false", parameters[1].Defaults.Single()); Assert.IsTrue(parameters[2].Hidden); Assert.IsNull(parameters[2].Defaults.Single());
        var info = await soap.LoadAsync("/Training/Example", default); Assert.AreEqual("literal-execution", info.ExecutionId); Assert.AreEqual(0, info.NumPages);
        Assert.AreEqual(info.ExecutionId, (await soap.SetAsync(info.ExecutionId, [new("applyFilter", "false")], default)).ExecutionId);
        Assert.AreEqual(info.ExecutionId, (await soap.InfoAsync(info.ExecutionId, default)).ExecutionId);
        var output = await soap.RenderAsync(info.ExecutionId, "HTML5", 2, default); Assert.AreEqual("<h2>Synthetic</h2>", Encoding.UTF8.GetString(output.Bytes));
        Assert.AreSequenceEqual(new[] { "chart", "style" }, output.Streams);
        var stream = await soap.StreamAsync(info.ExecutionId, "style", default); Assert.AreEqual("text/css", stream.MimeType); Assert.IsNotEmpty(stream.Bytes);
        var request = handler.Requests.Single(x => x.Root!.Element(SoapTransport.Envelope + "Body")!.Elements().Single().Name.LocalName == "GetItemParameters");
        Assert.DoesNotContain(x => x.Name.LocalName is "HistoryID" or "Credentials", request.Descendants());
        Assert.AreEqual("false", request.Descendants(SoapTransport.Management + "Value").Single().Value);
        foreach (var x in handler.Requests.Where(x => x.Descendants(SoapTransport.Execution + "Render").Any() || x.Descendants(SoapTransport.Execution + "RenderStream").Any()))
        {
            Assert.AreEqual(info.ExecutionId, x.Descendants(SoapTransport.Execution + "ExecutionID").Single().Value);
        }
        var properties = handler.Requests.Single(x => x.Descendants(SoapTransport.Management + "GetProperties").Any());
        Assert.AreEqual("Hidden", properties.Descendants(SoapTransport.Management + "Property").Single().Element(SoapTransport.Management + "Name")!.Value);
    }

    [TestMethod]
    [DataRow(MockFailure.Unauthorized, "credentials")]
    [DataRow(MockFailure.Forbidden, "credentials")]
    [DataRow(MockFailure.Redirect, "service")]
    [DataRow(MockFailure.Fault, "service")]
    [DataRow(MockFailure.Malformed, "service")]
    [DataRow(MockFailure.Dtd, "service")]
    [DataRow(MockFailure.Oversized, "limit")]
    [DataRow(MockFailure.Unavailable, "service")]
    public async Task TransportBoundsAndFailureCategoriesAreSafe(MockFailure failure, string code)
    {
        using var h = new Harness(); h.Mock.Failure = failure;
        var ex = await Assert.ThrowsExactlyAsync<PortalException>(() => h.Soap.ListAsync("/Training", default));
        Assert.AreEqual(code, ex.Code); Assert.ContainsSingle(h.Mock.Observations);
        Assert.DoesNotContain("private", ex.Message);
        Assert.Contains(message => message.Contains("Portal failure", StringComparison.Ordinal), h.Logger.Messages);
        if (failure == MockFailure.Fault) { Assert.Contains(message => message.Contains("private SQL", StringComparison.Ordinal), h.Logger.Messages); }
    }

    [TestMethod]
    public async Task TimeoutAndCallerCancellationReleaseSoapConcurrencySlots()
    {
        using var h = new Harness(); h.Options.RequestSeconds = 1;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Mock.TargetResponseGates["ListChildren|/Training"] = gate.Task;
        try
        {
            Assert.AreEqual("timeout", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Soap.ListAsync("/Training", default))).Code);
            Assert.Contains(m => m.Contains("stopped with timeout", StringComparison.Ordinal), h.Logger.Messages);
            h.Options.RequestSeconds = 30;
            using var cts = new CancellationTokenSource();
            var cancelled = h.Soap.ListAsync("/Training", cts.Token);
            await CatalogCacheTests.WaitUntil(() => h.Mock.ActiveCalls == 1);
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
            Assert.Contains(m => m.Contains("stopped with cancelled", StringComparison.Ordinal), h.Logger.Messages);
            Assert.AreEqual(0, h.Mock.ActiveCalls);
            h.Mock.TargetResponseGates.Clear(); Assert.IsNotEmpty(await h.Soap.ListAsync("/Training", default));
        }
        finally
        {
            h.Mock.TargetResponseGates.Clear(); gate.TrySetResult();
        }
    }

    [TestMethod]
    public async Task ChunkedResponseCannotBypassByteBounds()
    {
        using var h = new Harness(); h.Options.MaxSoapBytes = 1024;
        using var http = new HttpClient(new ChunkedHandler()); using var transport = new SoapTransport(http, h.Options, h.Logger);
        Assert.AreEqual("limit", (await Assert.ThrowsExactlyAsync<PortalException>(() => transport.CallAsync("ListChildren", false, [], null, default))).Code);
    }

    private sealed class LiteralHandler : HttpMessageHandler
    {
        public List<XDocument> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var xml = XDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); Requests.Add(xml);
            var op = xml.Root!.Element(SoapTransport.Envelope + "Body")!.Elements().Single().Name.LocalName;
            var file = op switch { "GetProperties" => "properties", "ListChildren" => "catalog", "GetItemParameters" => "parameters", "LoadReport" => "execution", "SetExecutionParameters" => "set-execution", "GetExecutionInfo" => "execution-info", "Render" => "render", "RenderStream" => "stream", _ => throw new InvalidOperationException() };
            var response = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file + ".xml"), ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "text/xml") };
        }
    }
    private sealed class ChunkedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var content = new StreamContent(new MemoryStream(new byte[2048]));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
