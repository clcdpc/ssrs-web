using System.Net;
using System.Text;
using System.Xml.Linq;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Soap;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class ManagementSoapContractTests
{
    private const string Management = "http://schemas.microsoft.com/sqlserver/reporting/2010/03/01/ReportServer";
    private const string Execution = "http://schemas.microsoft.com/sqlserver/2005/06/30/reporting/reportingservices";
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";

    [TestMethod]
    [DataRow("False", true)]
    [DataRow("false", true)]
    [DataRow("True", false)]
    [DataRow("true", false)]
    public async Task GetPropertiesUsesPropertiesInRequestAndValuesInResponse(string value, bool visible)
    {
        using var handler = new LiteralSoapHandler(Envelope("GetProperties", "<Values><Property><Name>Hidden</Name><Value>" + value + "</Value></Property></Values>"));
        using var http = new HttpClient(handler);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        Assert.AreEqual(visible, await new SsrsClient(transport, options).VisibleFolderAsync("/Training", default));
        XNamespace ns = Management;
        var request = Assert.ContainsSingle(handler.Request!.Root!.Element(Soap + "Body")!.Elements());
        Assert.AreEqual(ns + "GetProperties", request.Name);
        Assert.AreSequenceEqual(new[] { ns + "ItemPath", ns + "Properties" }, request.Elements().Select(e => e.Name));
        Assert.AreEqual("/Training", request.Element(ns + "ItemPath")!.Value);
        var property = Assert.ContainsSingle(request.Element(ns + "Properties")!.Elements());
        Assert.AreEqual(ns + "Property", property.Name);
        Assert.AreEqual(ns + "Name", Assert.ContainsSingle(property.Elements()).Name);
        Assert.AreEqual("Hidden", property.Value);
        Assert.DoesNotContain(e => e.Name.LocalName == "Values", request.Descendants());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("<Properties><Property><Name>Hidden</Name><Value>False</Value></Property></Properties>")]
    [DataRow("<Values/>")]
    [DataRow("<Values><Property><Name>Hidden</Name></Property></Values>")]
    [DataRow("<Values><Property><Name>Other</Name><Value>False</Value></Property></Values>")]
    [DataRow("<Values><Property><Name>Hidden</Name><Value>invalid</Value></Property></Values>")]
    [DataRow("<Values><Property><Name>Hidden</Name><Value>False</Value></Property><Unexpected/></Values>")]
    [DataRow("<Values xmlns='urn:wrong'><Property><Name>Hidden</Name><Value>False</Value></Property></Values>")]
    [DataRow("<Values/><Values/>")]
    public async Task MissingOrMalformedValuesAndLegacyPropertiesFailWithOperationContext(string values)
    {
        using var handler = new LiteralSoapHandler(Envelope("GetProperties", values));
        using var http = new HttpClient(handler);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        var exception = await Assert.ThrowsExactlyAsync<PortalException>(() => new SsrsClient(transport, options).VisibleFolderAsync("/Training", default));
        Assert.AreEqual("service", exception.Code);
        Assert.Contains("Values", exception.Message);
        Assert.AreEqual("GetProperties", FailureDiagnostics.Find(exception)!.Operation);
        Assert.AreEqual("response-contract", FailureDiagnostics.Find(exception)!.Failure);
    }

    [TestMethod]
    public async Task SyntheticGetPropertiesReturnsLiteralDocumentedValuesWrapper()
    {
        using var handler = new SyntheticSsrsHandler();
        using var http = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://synthetic.invalid/ReportServer/ReportService2010.asmx")
        {
            Content = new StringContent("<s:Envelope xmlns:s='http://schemas.xmlsoap.org/soap/envelope/'><s:Header/><s:Body><GetProperties xmlns='" + Management + "'><ItemPath>/Training</ItemPath><Properties><Property><Name>Hidden</Name></Property></Properties></GetProperties></s:Body></s:Envelope>", Encoding.UTF8, "text/xml")
        };
        request.Headers.Add("SOAPAction", "\"" + Management + "/GetProperties\"");
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        XNamespace ns = Management;
        var result = XDocument.Parse(await response.Content.ReadAsStringAsync()).Root!.Element(Soap + "Body")!.Element(ns + "GetPropertiesResponse")!;
        Assert.AreEqual(ns + "Values", Assert.ContainsSingle(result.Elements()).Name);
        Assert.AreEqual("False", result.Element(ns + "Values")!.Element(ns + "Property")!.Element(ns + "Value")!.Value);
        Assert.IsNull(result.Element(ns + "Properties"));
    }

    [TestMethod]
    public async Task DocumentedXmlBooleanAndNilNumericLexicalFormsAreHonored()
    {
        var parameters = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "parameters.xml"));
        parameters = parameters.Replace(">true<", "> 1 <", StringComparison.Ordinal).Replace(">false<", "> 0 <", StringComparison.Ordinal)
            .Replace("nil=\"true\"", "nil=\"1\"", StringComparison.Ordinal);
        using var handler = new LiteralSoapHandler(parameters);
        using var http = new HttpClient(handler);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        var result = await new SsrsClient(transport, options).ParametersAsync("/Training/Example", [], true, default);
        Assert.IsTrue(result[0].MultiValue);
        Assert.IsTrue(result[0].QueryDefault);
        Assert.IsFalse(result[0].Nullable);
        Assert.IsFalse(result[0].Hidden);
        Assert.IsNull(result[2].Defaults.Single());
    }

    [TestMethod]
    [DataRow("1", "0", true, false)]
    [DataRow("0", "1", false, true)]
    [DataRow(" 1 ", " 0 ", true, false)]
    public async Task ExecutionFlagsHonorNumericXmlBooleans(string credentials, string parameters, bool needsCredentials, bool needsParameters)
    {
        using var handler = new LiteralSoapHandler(Envelope("GetExecutionInfo", "<executionInfo><ExecutionID>example</ExecutionID><NumPages>0</NumPages><CredentialsRequired>" + credentials + "</CredentialsRequired><ParametersRequired>" + parameters + "</ParametersRequired></executionInfo>", Execution));
        using var http = new HttpClient(handler);
        var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" };
        using var transport = new SoapTransport(http, options, new CaptureLogger<SoapTransport>());
        var result = await new SsrsClient(transport, options).InfoAsync("example", default);
        Assert.AreEqual(needsCredentials, result.CredentialsRequired);
        Assert.AreEqual(needsParameters, result.ParametersRequired);
    }

    internal static string Envelope(string operation, string members, string ns = Management) =>
        "<s:Envelope xmlns:s='http://schemas.xmlsoap.org/soap/envelope/'><s:Body><" + operation + "Response xmlns='" + ns + "'>" + members + "</" + operation + "Response></s:Body></s:Envelope>";
}

// Literal upstream responses, independent of the synthetic SSRS implementation.
internal sealed class LiteralSoapHandler(string body, HttpStatusCode status = HttpStatusCode.OK, string media = "text/xml") : HttpMessageHandler
{
    public XDocument? Request { get; private set; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Request = XDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, media) };
        response.Headers.TryAddWithoutValidation("Set-Cookie", "UPSTREAM_COOKIE_SENTINEL=private");
        response.Headers.TryAddWithoutValidation("WWW-Authenticate", "Negotiate AUTH_CHALLENGE_SENTINEL");
        return response;
    }
}
