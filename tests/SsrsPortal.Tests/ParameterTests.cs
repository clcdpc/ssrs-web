using System.Text.Json;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Soap;
namespace SsrsPortal.Tests;

[TestClass]
public sealed class ParameterTests
{
    [TestMethod]
    [DataRow("1", "false", 71)]
    [DataRow("2", "false", 73)]
    [DataRow("3", "false", 72)]
    [DataRow("1", "true", 71)]
    [DataRow("2", "true", 73)]
    [DataRow("3", "true", 72)]
    public async Task MultiParentCascadeUsesBothParentsAndFalse(string library, string flag, int count)
    {
        using var h = new Harness(); var report = await h.Report();
        var (form, execution) = await h.Parameters.ResolveAsync(report, Harness.Inputs(library, flag), true, default);
        Assert.IsTrue(form.CanRun); Assert.AreEqual(count, form.Fields.Single(p => p.Name == "collections").OptionCount);
        Assert.Contains(v => v.Name == "applyCollectionFilter" && v.Value == flag, execution);
        var last = h.Mock.Observations.Last(p => p.Operation == "GetItemParameters").Request;
        Assert.Contains(x => x.Element(SoapTransport.Management + "Name")?.Value == "applyCollectionFilter" && x.Element(SoapTransport.Management + "Value")?.Value == flag, last.Descendants(SoapTransport.Management + "ParameterValue"));
        Assert.Contains(x => x.Element(SoapTransport.Management + "Name")?.Value == "library" && x.Element(SoapTransport.Management + "Value")?.Value == library, last.Descendants(SoapTransport.Management + "ParameterValue"));
    }

    [TestMethod]
    public async Task MissingBooleanIsOutstandingAndInitialDefaultsDoNotInventFalse()
    {
        using var h = new Harness(); var report = await h.Report();
        var (form, _) = await h.Parameters.ResolveAsync(report, new(null, true), false, default);
        Assert.IsFalse(form.CanRun); Assert.IsEmpty(form.Values["applyCollectionFilter"]);
        Assert.AreEqual("HasOutstandingDependencies", form.Fields.Single(p => p.Name == "collections").State);
        Assert.AreEqual("2026-01-01T00:00:00", form.Values["start"].Single()); Assert.IsNull(form.Values["note"].Single());
        Assert.DoesNotContain(p => p.Name == "internalMode", form.Fields); Assert.IsFalse(form.Values.ContainsKey("internalMode"));
    }

    [TestMethod]
    public async Task StaleSelectionsRemovedAndDefaultsFollowChangedParents()
    {
        using var h = new Harness(); var report = await h.Report();
        var old = Harness.Inputs("2", "true", ["1-off-1", "1-off-2"]);
        var (form, _) = await h.Parameters.ResolveAsync(report, old, false, default);
        Assert.DoesNotContain("1-off-1", form.Values["collections"]); Assert.Contains("2-on-1", form.Values["collections"]);
        Assert.IsNull(form.Fields.Single(p => p.Name == "collections").Error);
        Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ResolveAsync(report, old, true, default))).Code);
        var missingChild = Harness.Inputs("3", "false", []) with { Changed = ["library"] };
        var fresh = await h.Parameters.ResolveAsync(report, missingChild, true, default);
        Assert.AreEqual("3-off-1", fresh.Form.Values["collections"].Single());
    }

    [TestMethod]
    public async Task TypedNullBlankHiddenAndMultivalueInputsReachFreshExecution()
    {
        using var h = new Harness(); var report = await h.Report();
        var input = Harness.Inputs(collections: ["1-off-1", "1-off-2"]); input.Values!["note"] = [""];
        var result = await h.Execution.RunAsync("owner", report.Id, input, default);
        var set = h.Mock.Observations.Last(x => x.Operation == "SetExecutionParameters");
        var parameters = set.Request.Descendants(SoapTransport.Execution + "ParameterValue").ToArray();
        Assert.AreSequenceEqual(new[] { "1-off-1", "1-off-2" }, parameters.Where(x => x.Element(SoapTransport.Execution + "Name")!.Value == "collections").Select(x => x.Element(SoapTransport.Execution + "Value")!.Value));
        Assert.Contains(x => x.Element(SoapTransport.Execution + "Name")?.Value == "internalMode" && x.Element(SoapTransport.Execution + "Value")?.Value == "safe-default", parameters);
        Assert.Contains(x => x.Element(SoapTransport.Execution + "Name")?.Value == "note" && x.Element(SoapTransport.Execution + "Value")?.Value == "", parameters);
        input.Values["note"] = [null]; input.Values["start"] = ["2026-05-07"];
        var resolved = await h.Parameters.ResolveAsync(report, input, true, default);
        Assert.IsNull(resolved.Form.Values["material"].Single());
        Assert.AreEqual(50, resolved.Form.Fields.Single(p => p.Name == "material").OptionCount);
        Assert.IsNull(resolved.Form.Fields.Single(p => p.Name == "material").Error);
        Assert.Contains(p => p.Name == "note" && p.Value == null, resolved.ExecutionValues);
        Assert.Contains(p => p.Name == "start" && p.Value == "2026-05-07T00:00:00", resolved.ExecutionValues);
        var nullRequest = h.Mock.Observations.Last(p => p.Operation == "GetItemParameters").Request.Descendants(SoapTransport.Management + "ParameterValue").Single(p => p.Element(SoapTransport.Management + "Name")!.Value == "note");
        Assert.IsNull(nullRequest.Element(SoapTransport.Management + "Value"));
        Assert.MatchesRegex("^[0-9a-f]{64}$", result.Token);
        Assert.DoesNotContain(m => m.Contains("safe-default", StringComparison.Ordinal) || m.Contains("1-off-1", StringComparison.Ordinal) || m.Contains("Synthetic library", StringComparison.Ordinal), h.Logger.Messages);
    }

    [TestMethod]
    [DataRow("library", "999")]
    [DataRow("library", "abc")]
    [DataRow("applyCollectionFilter", "2")]
    [DataRow("start", "May 7 2026")]
    [DataRow("ratio", "NaN")]
    [DataRow("ratio", "Infinity")]
    [DataRow("internalMode", "unsafe")]
    [DataRow("unknown", "anything")]
    public async Task ExecutionRejectsInvalidTypedOptionHiddenAndUnknownValues(string name, string value)
    {
        using var h = new Harness(); var report = await h.Report(); var input = Harness.Inputs(); input.Values![name] = [value];
        Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Execution.RunAsync("user", report.Id, input, default))).Code);
        Assert.DoesNotContain(o => o.Operation == "LoadReport", h.Mock.Observations); Assert.AreEqual(0, h.Sessions.Snapshot().Count);
    }

    [TestMethod]
    public async Task MetadataOnlyDynamicStateDiffersFromRuntimeQueryFailure()
    {
        using var h = new Harness(); var report = await h.Report();
        Assert.AreEqual("DynamicValuesUnavailable", (await h.Soap.ParametersAsync(report.Path, [], false, default))[0].State);
        h.Mock.ParameterQueryUnavailable = true;
        var (form, _) = await h.Parameters.ResolveAsync(report, Harness.Inputs(), false, default);
        Assert.Contains(p => p.State == "DynamicValuesUnavailable" && p.Error != null, form.Fields);
        Assert.AreEqual("query", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ResolveAsync(report, Harness.Inputs(), true, default))).Code);
    }

    [TestMethod]
    public async Task Complete4192ChoicesLoadSeparatelyAndConfiguredLimitsStillApply()
    {
        using var h = new Harness(); var report = await h.Report("Circulation By Workstation");
        var input = new ParameterInput(new Dictionary<string, string?[]> { ["library"] = ["1"], ["workstations"] = ["4192"] });
        var resolved = await h.Parameters.ResolveAsync(report, input, true, default);
        Assert.AreEqual(4192, resolved.Form.Fields.Single(p => p.Name == "workstations").OptionCount);
        Assert.IsEmpty(resolved.Form.Fields.Single(p => p.Name == "workstations").Options);
        var choices = await h.Parameters.ChoicesAsync(report, input, "workstations", default);
        Assert.AreEqual(4192, choices.Options.Length);
        Assert.AreEqual("4192", choices.Options[^1].Value);
        h.Options.MaxOptions = 4000;
        Assert.AreEqual("limit", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ChoicesAsync(report, input, "workstations", default))).Code);
    }
}
