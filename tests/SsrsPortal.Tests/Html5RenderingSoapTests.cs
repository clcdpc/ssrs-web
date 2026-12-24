using System.Net;
using System.Text;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Soap;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class Html5RenderingSoapTests
{
    // Independent, literal value from the operator's successful DEV experiment.
    private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
    private const string Callback = "SsrsPortalAction_0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly XNamespace E = "http://schemas.microsoft.com/sqlserver/2005/06/30/reporting/reportingservices";
    private static readonly XNamespace S = "http://schemas.xmlsoap.org/soap/envelope/";

    [TestMethod]
    [DataRow(null)]
    [DataRow(Callback)]
    public async Task Html5UsesVerifiedHttpHeaderAndPreservesSoapAndDeviceSettings(string? callback)
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        await new SsrsClient(transport, options).RenderAsync("literal-execution", "HTML5", 3, default, callback);

        Assert.AreEqual(BrowserUserAgent, handler.UserAgent);
        Assert.AreEqual(HttpMethod.Post, handler.Method);
        Assert.AreEqual("https://synthetic.invalid/ReportServer/ReportExecution2005.asmx", handler.Endpoint);
        Assert.AreEqual("\"" + E + "/Render\"", handler.Action);
        Assert.AreEqual("text/xml; charset=utf-8", handler.ContentType);
        var root = handler.Request!.Root!;
        Assert.AreEqual("literal-execution", root.Element(S + "Header")!.Element(E + "ExecutionHeader")!.Element(E + "ExecutionID")!.Value);
        var body = Assert.ContainsSingle(root.Element(S + "Body")!.Elements());
        Assert.AreEqual(E + "Render", body.Name);
        Assert.AreSequenceEqual(new[] { E + "Format", E + "DeviceInfo" }, body.Elements().Select(e => e.Name));
        Assert.AreEqual("HTML5", body.Element(E + "Format")!.Value);
        var device = XElement.Parse(body.Element(E + "DeviceInfo")!.Value);
        Assert.AreSequenceEqual(callback is null ? new[] { "HTMLFragment", "Section" } : ["HTMLFragment", "Section", "ActionScript"],
            device.Elements().Select(e => e.Name.LocalName));
        Assert.AreEqual("True", device.Element("HTMLFragment")!.Value);
        Assert.AreEqual("3", device.Element("Section")!.Value);
        Assert.AreEqual(callback, device.Element("ActionScript")?.Value);
        Assert.IsEmpty(http.DefaultRequestHeaders.UserAgent);
    }

    [TestMethod]
    [DataRow("PDF")]
    [DataRow("EXCELOPENXML")]
    [DataRow("WORDOPENXML")]
    [DataRow("CSV")]
    public async Task ExportsAfterInteractiveRenderDoNotInheritHeaderOrDeviceSettings(string format)
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        var client = new SsrsClient(transport, options);
        await client.RenderAsync("literal-execution", "HTML5", 2, default, Callback);
        Assert.AreEqual(BrowserUserAgent, handler.UserAgent);
        await client.RenderAsync("literal-execution", format, 2, default, Callback);
        Assert.IsNull(handler.UserAgent);
        Assert.AreEqual(format, handler.Request!.Descendants(E + "Format").Single().Value);
        Assert.AreEqual("<DeviceInfo/>", handler.Request.Descendants(E + "DeviceInfo").Single().Value);
        Assert.IsEmpty(http.DefaultRequestHeaders.UserAgent);
    }

    [TestMethod]
    public async Task Html5HeaderIsDeterministicWithoutChangingSharedHttpClientDefaults()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SyntheticCaller/1.0");
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        var client = new SsrsClient(transport, options);
        await client.RenderAsync("literal-execution", "HTML5", 1, default, Callback);
        Assert.AreEqual(BrowserUserAgent, handler.UserAgent);
        await client.RenderAsync("literal-execution", "PDF", 1, default);
        Assert.AreEqual("SyntheticCaller/1.0", handler.UserAgent);
        Assert.AreEqual("SyntheticCaller/1.0", http.DefaultRequestHeaders.UserAgent.ToString());
    }

    [TestMethod]
    [DataRow("normal", false)]
    [DataRow("normal", true)]
    [DataRow("reportviewer", false)]
    [DataRow("reportviewer", true)]
    public async Task SyntheticRendererOmitsInteractiveControlsWhenRequiredHeaderIsRemoved(string behavior, bool stripHeader)
    {
        using var mock = new SyntheticSsrsHandler();
        using var filter = new HeaderFilter(mock, stripHeader);
        using var http = new HttpClient(filter);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        var client = new SsrsClient(transport, options);
        var execution = await client.LoadAsync(SyntheticSsrsHandler.Expandable, default);
        await client.SetAsync(execution.ExecutionId, [new("initiallyExpanded", "false"), new("behavior", behavior)], default);
        var result = await client.RenderAsync(execution.ExecutionId, "HTML5", 1, default, Callback);
        var html = Encoding.UTF8.GetString(result.Bytes);
        var document = new HtmlParser().ParseDocument(html);
        Assert.AreEqual(!stripHeader, document.QuerySelectorAll("a[onclick] > img").Length > 0);
        Assert.AreEqual(!stripHeader, html.Contains(Callback, StringComparison.Ordinal));
        Assert.AreEqual(!stripHeader, html.Contains("TogglePlus", StringComparison.Ordinal));
        if (behavior == "reportviewer") { Assert.Contains("15", document.QuerySelector("table.system-items")!.TextContent); }
        Assert.AreEqual(stripHeader ? "" : BrowserUserAgent, Assert.ContainsSingle(o => o.Operation == "Render", mock.Observations).UserAgent);
    }

    private sealed class HeaderFilter(HttpMessageHandler inner, bool stripHeader) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (stripHeader) { request.Headers.Remove("User-Agent"); }
            return base.SendAsync(request, ct);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string? UserAgent { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? Endpoint { get; private set; }
        public string? Action { get; private set; }
        public string? ContentType { get; private set; }
        public XDocument? Request { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            UserAgent = request.Headers.Contains("User-Agent") ? request.Headers.UserAgent.ToString() : null;
            Method = request.Method;
            Endpoint = request.RequestUri!.AbsoluteUri;
            Action = request.Headers.GetValues("SOAPAction").Single();
            ContentType = request.Content!.Headers.ContentType!.ToString();
            Request = XDocument.Parse(await request.Content.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "render.xml"), ct), Encoding.UTF8, "text/xml")
            };
        }
    }
}
