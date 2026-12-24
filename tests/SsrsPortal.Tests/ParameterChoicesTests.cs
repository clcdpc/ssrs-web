using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using SsrsPortal.Core;
using SsrsPortal.Soap;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class ParameterChoicesTests
{
    [TestMethod]
    [DataRow("Compact Inputs", "format", 5)]
    [DataRow("Holds Ratio", "library", 19)]
    [DataRow("Single Choice Showcase", "branch", 152)]
    [DataRow("Single Choice Showcase", "workstation", 4192)]
    public async Task CompleteListsHaveNoPagingAndFormPayloadContainsOnlySelectedLabels(string name, string parameter, int count)
    {
        using var h = new Harness(); var report = await h.Report(name);
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        foreach (var f in form.Fields)
        {
            Assert.IsEmpty(f.Options);
        }
        var input = new ParameterInput(form.Values, Defaulted: form.Defaulted);
        var choices = await h.Parameters.ChoicesAsync(report, input, parameter, default);
        Assert.AreEqual(count, choices.Options.Length);
        Assert.AreEqual(form.Fields.Single(f => f.Name == parameter).OptionsKey, choices.OptionsKey);
        foreach (var o in choices.Options)
        {
            Assert.IsNotNull(o.Label);
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(form);
        Assert.IsInRange(1, 14000, json.Length); // Not thousands of unselected labels on each refresh.
    }

    [TestMethod]
    public async Task ParentChangesInvalidateChoicesButUnrelatedAndOwnSelectionEditsReuseTheKey()
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var first = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        first.Values["branch"] = ["21"];
        var changed = (await h.Parameters.ResolveAsync(report, new(first.Values, Changed: ["branch"], Defaulted: first.Defaulted), false, default)).Form;
        Assert.AreNotEqual(Key(first, "department"), Key(changed, "department"));
        Assert.AreEqual(Key(first, "branch"), Key(changed, "branch"));
        Assert.AreEqual(Key(first, "workstation"), Key(changed, "workstation"));
        changed.Values["note"] = ["Unrelated edit"];
        var unrelated = (await h.Parameters.ResolveAsync(report, new(changed.Values, Changed: ["note"], Defaulted: changed.Defaulted), false, default)).Form;
        Assert.AreEqual(Key(changed, "department"), Key(unrelated, "department"));
        var choices = await h.Parameters.ChoicesAsync(report, new(unrelated.Values, Defaulted: unrelated.Defaulted), "department", default);
        Assert.AreEqual(Key(unrelated, "department"), choices.OptionsKey);
        Assert.AreEqual("21-team", choices.Options[0].Value);
    }

    [TestMethod]
    public async Task TransitiveParentsInvalidateEvenWhenTheActualChoicesAreIdentical()
    {
        using var h = new Harness(wrapHandler: inner => new TransitiveChoices(inner));
        var report = await h.Report("Single Choice Showcase");
        var first = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        first.Values["branch"] = ["21"];
        first.Values["department"] = ["shared"];
        var changed = (await h.Parameters.ResolveAsync(report, new(first.Values, Changed: ["branch", "department"], Defaulted: first.Defaulted), false, default)).Form;
        Assert.AreNotEqual(Key(first, "workstation"), Key(changed, "workstation"));
        changed.Values["branch"] = ["22"];
        var transitive = (await h.Parameters.ResolveAsync(report, new(changed.Values, Changed: ["branch"], Defaulted: changed.Defaulted), false, default)).Form;
        Assert.AreEqual("shared", Assert.ContainsSingle(transitive.Values["department"]));
        Assert.AreNotEqual(Key(changed, "workstation"), Key(transitive, "workstation"));
    }

    [TestMethod]
    public async Task ChangedLabelsInvalidateTheCollectionEvenWhenCountAndParentValuesStayTheSame()
    {
        var changeLabels = false;
        using var h = new Harness(wrapHandler: inner => new TransitiveChoices(inner, () => changeLabels));
        var report = await h.Report("Single Choice Showcase");
        var first = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        changeLabels = true;
        var choices = await h.Parameters.ChoicesAsync(report, new(first.Values, Defaulted: first.Defaulted), "workstation", default);
        Assert.AreEqual(4192, choices.Options.Length);
        Assert.AreNotEqual(Key(first, "workstation"), choices.OptionsKey);
        Assert.EndsWith(" updated", choices.Options[^1].Label);
    }

    [TestMethod]
    [DataRow("internal")]
    [DataRow("lines")]
    [DataRow("unknown")]
    public async Task ChoicesRejectHiddenFreeEntryAndUnknownParameters(string name)
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ChoicesAsync(report, new(null), name, default))).Code);
    }

    [TestMethod]
    public async Task ChoicesEnforceUnavailableOutstandingCancellationAndPolicy()
    {
        using var h = new Harness(); var report = await h.Report();
        Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ChoicesAsync(report, new(null), "collections", default))).Code);
        h.Mock.ParameterQueryUnavailable = true;
        Assert.AreEqual("query", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ChoicesAsync(report, Harness.Inputs(), "collections", default))).Code);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var before = h.Mock.Observations.Length;
        await Assert.ThrowsAsync<OperationCanceledException>(() => h.Parameters.ChoicesAsync(report, Harness.Inputs(), "library", cancelled.Token));
        Assert.AreEqual(before, h.Mock.Observations.Length);
        h.Options.ExcludedPrefixes = [report.Path];
        Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ChoicesAsync(report, Harness.Inputs(), "library", default))).Code);
    }

    [TestMethod]
    public async Task CompleteChoiceEndpointRetainsAuthenticationCsrfRequestLimitsAndTypedValues()
    {
        await using var factory = new PortalFactory(); using var anonymous = factory.Browser();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/reports/x/options/branch", new { })).StatusCode);
        using var user = await factory.Login(); var id = await user.Id("Single Choice Showcase");
        var url = "/api/reports/" + id + "/options/branch";
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Http.PostAsJsonAsync(url, new ParameterInput(null))).StatusCode);
        using var response = await user.Post(url, new ParameterInput(null));
        response.EnsureSuccessStatusCode();
        Assert.AreEqual(152, (await response.Content.ReadFromJsonAsync<ParameterChoices>())!.Options.Length);
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Post("/api/reports/unknown/options/branch", new ParameterInput(null))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Post(url, new ParameterInput(new() { ["branch"] = [new string('x', 2049)] }))).StatusCode);
        // TestServer does not implement Kestrel's body limit; the value bound still rejects this.
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Post(url, new { values = new { branch = new[] { new string('x', 300000) } } })).StatusCode);
    }

    [TestMethod]
    public async Task StableWidthCategoriesUseTypesAndSemanticMetadata()
    {
        using var h = new Harness(); var report = await h.Report("Compact Inputs");
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        foreach (var (name, width) in new[] { ("OrganizationID", "number"), ("percentage", "number"), ("inactive", "boolean"),
            ("reportYear", "short"), ("materialCode", "short"), ("sortDirection", "short"), ("expression", "text"), ("format", "choice") })
        {
            Assert.AreEqual(width, form.Fields.Single(f => f.Name == name).Width);
        }
        form.Values["materialCode"] = ["A substantially longer value is still editable"];
        var edited = (await h.Parameters.ResolveAsync(report, new(form.Values, Changed: ["materialCode"]), true, default)).Form;
        Assert.AreEqual("short", edited.Fields.Single(f => f.Name == "materialCode").Width);
    }

    private static string Key(ParameterForm form, string name) => form.Fields.Single(f => f.Name == name).OptionsKey;

    private sealed class TransitiveChoices(HttpMessageHandler inner, Func<bool>? changeLabels = null) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var workstation = xml.Descendants(SoapTransport.Management + "ItemParameter")
                .SingleOrDefault(p => p.Element(SoapTransport.Management + "Name")?.Value == "workstation");
            if (workstation != null)
            {
                workstation.Element(SoapTransport.Management + "Dependencies")!.Add(new XElement(SoapTransport.Management + "Dependency", "department"));
                if (changeLabels?.Invoke() == true)
                {
                    foreach (var label in workstation.Descendants(SoapTransport.Management + "Label")) { label.Value += " updated"; }
                }
                response.Content = new StringContent(xml.ToString(), System.Text.Encoding.UTF8, "text/xml");
            }
            return response;
        }
    }
}
