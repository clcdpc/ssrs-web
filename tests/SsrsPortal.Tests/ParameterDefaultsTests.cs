using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using SsrsPortal.Core;
using SsrsPortal.Services;
using SsrsPortal.Soap;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class ParameterDefaultsTests
{
    private static readonly XNamespace Management = "http://schemas.microsoft.com/sqlserver/reporting/2010/03/01/ReportServer";
    private static readonly XNamespace Execution = "http://schemas.microsoft.com/sqlserver/2005/06/30/reporting/reportingservices";
    // This envelope is independent of the production parser and the mock response builder.
    [TestMethod]
    public async Task LiteralDefaultsNormalizeTypesAndPreserveNullBlankMultiAndHiddenValues()
    {
        using var wire = new ParameterWire();
        var result = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), true, default);
        Assert.IsTrue(result.Form.CanRun);
        Assert.AreEqual("21", Assert.ContainsSingle(result.Form.Values["branch"]));
        Assert.AreEqual("false", Assert.ContainsSingle(result.Form.Values["enabled"]));
        Assert.AreEqual("2026-10-30T09:15:23.1234567", Assert.ContainsSingle(result.Form.Values["start"]));
        Assert.IsNull(Assert.ContainsSingle(result.Form.Values["note"]));
        Assert.AreEqual("", Assert.ContainsSingle(result.Form.Values["blank"]));
        Assert.AreEqual("1.5", Assert.ContainsSingle(result.Form.Values["ratio"]));
        Assert.AreSequenceEqual(new[] { "a", "b" }, result.Form.Values["tags"]);
        Assert.DoesNotContain(f => f.Name == "internal", result.Form.Fields);
        Assert.Contains(v => v.Name == "internal" && v.Value == "server default", result.ExecutionValues);
        Assert.IsInRange(1, 3, wire.Handler.Requests.Count);
    }

    [TestMethod]
    public async Task ExplicitlyClearedQueryDefaultStaysClearedAcrossRefreshAndExecution()
    {
        using var h = new Harness();
        var report = await h.Report();
        var input = Harness.Inputs();
        input.Values!["material"] = [];
        var result = await h.Parameters.ResolveAsync(report, input, false, default);
        Assert.IsEmpty(result.Form.Values["material"]);
        Assert.IsFalse(result.Form.CanRun);
        Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ResolveAsync(report, input, true, default))).Code);
    }

    [TestMethod]
    [DataRow("2026-10-30", "2026-10-30T00:00:00")]
    [DataRow("2026-10-30T09:15", "2026-10-30T09:15:00")]
    [DataRow("2026-10-30T09:15:23", "2026-10-30T09:15:23")]
    [DataRow("2026-10-30T09:15:23.1", "2026-10-30T09:15:23.1")]
    [DataRow("2026-10-30T09:15:23.123", "2026-10-30T09:15:23.123")]
    [DataRow("2026-10-30T09:15:23.1234567", "2026-10-30T09:15:23.1234567")]
    [DataRow("2026-10-30T09:15:23Z", "2026-10-30T09:15:23Z")]
    [DataRow("2026-10-30T09:15Z", "2026-10-30T09:15:00Z")]
    [DataRow("2026-10-30T09:15:23.1234567Z", "2026-10-30T09:15:23.1234567Z")]
    [DataRow("2026-10-30T09:15:23.123-04:00", "2026-10-30T09:15:23.123-04:00")]
    [DataRow("2026-10-30T09:15:23.1234567+05:45", "2026-10-30T09:15:23.1234567+05:45")]
    [DataRow("2026-10-30T09:15-04:00", "2026-10-30T09:15:00-04:00")]
    [DataRow("2026-10-30T09:15:23+14:00", "2026-10-30T09:15:23+14:00")]
    [DataRow("2026-10-30T09:15:23-14:00", "2026-10-30T09:15:23-14:00")]
    public async Task IsoDatePrecisionAndOffsetSurviveToExecution(string value, string expected)
    {
        using var h = new Harness();
        var report = await h.Report();
        var input = Harness.Inputs();
        input.Values!["start"] = [value];
        var result = await h.Parameters.ResolveAsync(report, input, true, default);
        Assert.AreEqual(expected, Assert.ContainsSingle(result.Form.Values["start"]));
        Assert.Contains(p => p.Name == "start" && p.Value == expected, result.ExecutionValues);
        await h.Soap.SetAsync((await h.Soap.LoadAsync(report.Path, default)).ExecutionId, result.ExecutionValues, default);
        Assert.Contains(p => p.Element(Execution + "Name")!.Value == "start" && p.Element(Execution + "Value")!.Value == expected,
            h.Mock.Observations.Last(o => o.Operation == "SetExecutionParameters").Request.Descendants(Execution + "ParameterValue"));
    }

    [TestMethod]
    [DataRow("9/1/2026 12:00:00 AM", "2026-09-01T00:00:00")]
    [DataRow("9/30/2026 11:59:59 PM", "2026-09-30T23:59:59")]
    [DataRow("9/1/2026 12:00:00 PM", "2026-09-01T12:00:00")]
    [DataRow("9/1/2026 1:00:00 PM", "2026-09-01T13:00:00")]
    [DataRow("9/1/2026 11:59:59 PM", "2026-09-01T23:59:59")]
    [DataRow("2/29/2024 12:00:00 AM", "2024-02-29T00:00:00")]
    public async Task SsrsDatesNormalizeIdenticallyInMetadataAndIncomingValuesAcrossCultures(string value, string expected)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var culture in new[] { CultureInfo.InvariantCulture, new("en-GB"), new("fr-FR"), new("ar-SA") })
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
                using var wire = new ParameterWire(); wire.Handler.Fixture = "dev-date-defaults";
                wire.Handler.Transform = (_, xml) => xml.Descendants(Management + "DefaultValues").First().Elements().Single().Value = value;
                var defaults = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), true, default);
                Assert.AreEqual(expected, Assert.ContainsSingle(defaults.Form.Values["beginDate"]));
                Assert.Contains("beginDate", defaults.Form.Defaulted);
                var incoming = await wire.Parameters.ResolveAsync(wire.Report,
                    new(new() { ["beginDate"] = [value], ["endDate"] = ["9/30/2026 11:59:59 PM"] }, Changed: ["beginDate"]), true, default);
                Assert.IsTrue(incoming.Form.CanRun);
                Assert.AreEqual(expected, Assert.ContainsSingle(incoming.Form.Values["beginDate"]));
                Assert.AreEqual("2026-09-30T23:59:59", Assert.ContainsSingle(incoming.Form.Values["endDate"]));
                Assert.DoesNotContain("beginDate", incoming.Form.Defaulted);
                var again = await wire.Parameters.ResolveAsync(wire.Report, new(incoming.Form.Values, Defaulted: incoming.Form.Defaulted), true, default);
                Assert.AreEqual(expected, Assert.ContainsSingle(again.Form.Values["beginDate"]));
                await wire.Soap.SetAsync("literal-execution", again.ExecutionValues, default);
                Assert.AreSequenceEqual(new[] { new ParameterValue("beginDate", expected), new("endDate", "2026-09-30T23:59:59") }, SentExecutionValues(wire));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [TestMethod]
    [DataRow("2026-02-30T00:00:00")]
    [DataRow("10/30/2026")]
    [DataRow("2026-10-30T09:15:23.12345678")]
    [DataRow("2026-10-30T09:15:23+25:00")]
    [DataRow("2026-10-30T09:15:23.")]
    [DataRow("2026-10-30T09:15:23.12345678Z")]
    [DataRow("2026-10-30T09:15:23+14:01")]
    [DataRow("2026-10-30T09:15:23-14:01")]
    [DataRow("2026-10-30T09:15:23+04:60")]
    [DataRow("2026-10-30T09:15:23+0400")]
    [DataRow("2026-10-30T09:15:23.Z")]
    [DataRow("2/29/2025 12:00:00 AM")]
    [DataRow("2/30/2026 12:00:00 AM")]
    [DataRow("13/1/2026 12:00:00 AM")]
    [DataRow("9/31/2026 11:59:59 PM")]
    [DataRow("30/9/2026 11:59:59 PM")]
    [DataRow("9/1/2026")]
    [DataRow("01/09/2026")]
    [DataRow("September 1, 2026")]
    [DataRow("9/1/2026 13:00:00 PM")]
    [DataRow("9/1/2026 12:60:00 AM")]
    [DataRow("9/1/2026 12:00:60 AM")]
    [DataRow("9/1/2026 12:00:00 XM")]
    [DataRow("9/1/2026 12:00:00")]
    [DataRow("9/1/2026 12:00 AM")]
    [DataRow("9/1/2026 12:00:00 AMZ")]
    public async Task InvalidOrAmbiguousDatesRemainRejected(string value)
    {
        using var h = new Harness();
        var input = Harness.Inputs();
        input.Values!["start"] = [value];
        var report = await h.Report();
        Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ResolveAsync(report, input, true, default))).Code);
        using var wire = new ParameterWire(); wire.Handler.Fixture = "dev-date-defaults";
        wire.Handler.Transform = (_, xml) => xml.Descendants(Management + "DefaultValues").First().Elements().Single().Value = value;
        var form = (await wire.Parameters.ResolveAsync(wire.Report, new(null, true), false, default)).Form;
        Assert.IsFalse(form.CanRun);
        Assert.IsEmpty(form.Values["beginDate"]);
        Assert.IsNotNull(form.Fields.Single(f => f.Name == "beginDate").Error);
        Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => wire.Parameters.ResolveAsync(wire.Report, new(null, true), true, default))).Code);
    }

    [TestMethod]
    public async Task CapturedDevDateDefaultsNormalizeAndReachSetExecutionParametersWithSeconds()
    {
        using var wire = new ParameterWire(); wire.Handler.Fixture = "dev-date-defaults";
        var metadata = await wire.Soap.ParametersAsync(wire.Report.Path, [], true, default);
        Assert.AreEqual("9/1/2026 12:00:00 AM", Assert.ContainsSingle(metadata[0].Defaults));
        Assert.AreEqual("9/30/2026 11:59:59 PM", Assert.ContainsSingle(metadata[1].Defaults));
        var resolved = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), true, default);
        Assert.IsTrue(resolved.Form.CanRun);
        Assert.AreEqual("2026-09-01T00:00:00", Assert.ContainsSingle(resolved.Form.Values["beginDate"]));
        Assert.AreEqual("2026-09-30T23:59:59", Assert.ContainsSingle(resolved.Form.Values["endDate"]));
        Assert.AreSequenceEqual(new[] { "beginDate", "endDate" }, resolved.Form.Defaulted);
        var again = await wire.Parameters.ResolveAsync(wire.Report, new(resolved.Form.Values, Defaulted: resolved.Form.Defaulted), true, default);
        Assert.IsTrue(again.Form.CanRun);
        Assert.AreSequenceEqual(resolved.Form.Defaulted, again.Form.Defaulted);
        await wire.Soap.SetAsync("literal-execution", again.ExecutionValues, default);
        var sent = wire.Handler.Requests.Last().Descendants(Execution + "ParameterValue").ToArray();
        Assert.Contains(p => p.Element(Execution + "Name")!.Value == "beginDate" && p.Element(Execution + "Value")!.Value == "2026-09-01T00:00:00", sent);
        Assert.Contains(p => p.Element(Execution + "Name")!.Value == "endDate" && p.Element(Execution + "Value")!.Value == "2026-09-30T23:59:59", sent);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DateDefaultsAndManualEditsKeepProvenanceAcrossUnrelatedRefreshAndExecution(bool manualEdit)
    {
        using var wire = new ParameterWire(); wire.Handler.Fixture = "dev-date-defaults";
        wire.Handler.Transform = (_, xml) => xml.Descendants(Management + "Parameters").Single().Add(NoteParameter());
        var initial = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), false, default);
        Assert.IsTrue(initial.Form.CanRun);
        var expectedBegin = "2026-09-01T00:00:00";
        if (manualEdit)
        {
            expectedBegin = "2026-10-01T01:02:03";
            initial.Form.Values["beginDate"] = [expectedBegin];
            initial = await wire.Parameters.ResolveAsync(wire.Report,
                new(initial.Form.Values, Changed: ["beginDate"], Defaulted: initial.Form.Defaulted), false, default);
        }
        initial.Form.Values["note"] = ["edited unrelated note"];
        var refreshed = await wire.Parameters.ResolveAsync(wire.Report,
            new(initial.Form.Values, Changed: ["note"], Defaulted: initial.Form.Defaulted), false, default);
        Assert.IsTrue(refreshed.Form.CanRun);
        Assert.AreEqual(expectedBegin, Assert.ContainsSingle(refreshed.Form.Values["beginDate"]));
        Assert.AreEqual("2026-09-30T23:59:59", Assert.ContainsSingle(refreshed.Form.Values["endDate"]));
        Assert.AreEqual(!manualEdit, refreshed.Form.Defaulted.Contains("beginDate"));
        Assert.Contains("endDate", refreshed.Form.Defaulted);
        Assert.DoesNotContain("note", refreshed.Form.Defaulted);
        var execution = await wire.Parameters.ResolveAsync(wire.Report,
            new(refreshed.Form.Values, Defaulted: refreshed.Form.Defaulted), true, default);
        await wire.Soap.SetAsync("literal-execution", execution.ExecutionValues, default);
        Assert.AreSequenceEqual(new[] { new ParameterValue("beginDate", expectedBegin), new("endDate", "2026-09-30T23:59:59"), new("note", "edited unrelated note") },
            SentExecutionValues(wire));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CascadingDatesUseCurrentParentsAndPreserveManualDates(bool manualEdit)
    {
        using var wire = new ParameterWire(); wire.Handler.Fixture = "dev-date-defaults";
        wire.Handler.Transform = (request, xml) =>
        {
            var values = request.Descendants(Management + "ParameterValue").ToDictionary(p => p.Element(Management + "Name")!.Value,
                p => p.Element(Management + "Value")?.Value);
            var parameters = xml.Descendants(Management + "Parameters").Single();
            parameters.AddFirst(new XElement(Management + "ItemParameter", new XElement(Management + "Name", "period"),
                new XElement(Management + "ParameterTypeName", "String"), new XElement(Management + "PromptUser", "true"),
                new XElement(Management + "DefaultValues", new XElement(Management + "Value", "september")),
                new XElement(Management + "ParameterStateName", "HasValidValue")));
            parameters.Add(NoteParameter());
            foreach (var p in parameters.Elements().Where(p => p.Element(Management + "ParameterTypeName")!.Value == "DateTime"))
            {
                var begin = p.Element(Management + "Name")!.Value == "beginDate";
                var parent = begin ? "period" : "beginDate";
                p.Add(new XElement(Management + "Dependencies", new XElement(Management + "Dependency", parent)),
                    new XElement(Management + "DefaultValuesQueryBased", "true"));
                if (!values.TryGetValue(parent, out var current))
                {
                    // Omitted parents let SSRS evaluate its September default
                    // context. Those dates must wait for the current parent wave.
                    continue;
                }
                else
                {
                    p.Element(Management + "DefaultValues")!.Elements().Single().Value = begin
                        ? current == "october" ? "10/1/2026 12:00:00 AM" : "9/1/2026 12:00:00 AM"
                        : current!.StartsWith("2026-11", StringComparison.Ordinal) ? "11/30/2026 11:59:59 PM"
                        : current.StartsWith("2026-10", StringComparison.Ordinal) ? "10/31/2026 11:59:59 PM" : "9/30/2026 11:59:59 PM";
                }
            }
        };
        var initial = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), false, default);
        Assert.IsTrue(initial.Form.CanRun);
        Assert.AreEqual("2026-09-01T00:00:00", Assert.ContainsSingle(initial.Form.Values["beginDate"]));
        Assert.AreEqual("2026-09-30T23:59:59", Assert.ContainsSingle(initial.Form.Values["endDate"]));
        if (manualEdit)
        {
            initial.Form.Values["beginDate"] = ["2026-11-02T01:02:03"];
            initial = await wire.Parameters.ResolveAsync(wire.Report,
                new(initial.Form.Values, Changed: ["beginDate"], Defaulted: initial.Form.Defaulted), false, default);
        }
        initial.Form.Values["period"] = ["october"];
        wire.Handler.Requests.Clear();
        var changed = await wire.Parameters.ResolveAsync(wire.Report,
            new(initial.Form.Values, Changed: ["period"], Defaulted: initial.Form.Defaulted), false, default);
        var expectedBegin = manualEdit ? "2026-11-02T01:02:03" : "2026-10-01T00:00:00";
        var expectedEnd = manualEdit ? "2026-11-30T23:59:59" : "2026-10-31T23:59:59";
        Assert.IsTrue(changed.Form.CanRun);
        Assert.AreEqual(expectedBegin, Assert.ContainsSingle(changed.Form.Values["beginDate"]));
        Assert.AreEqual(expectedEnd, Assert.ContainsSingle(changed.Form.Values["endDate"]));
        Assert.AreEqual(!manualEdit, changed.Form.Defaulted.Contains("beginDate"));
        Assert.Contains("endDate", changed.Form.Defaulted);
        // Every evaluated wave must omit stale defaults, including the response
        // whose endDate was evaluated before beginDate changed in that same wave.
        foreach (var request in wire.Handler.Requests.Skip(1))
        {
            var sent = request.Descendants(Management + "ParameterValue").ToArray();
            Assert.Contains(p => p.Element(Management + "Name")!.Value == "period" && p.Element(Management + "Value")!.Value == "october", sent);
            Assert.DoesNotContain(p => p.Element(Management + "Name")!.Value == "endDate" && p.Element(Management + "Value")!.Value != expectedEnd, sent);
        }
        changed.Form.Values["note"] = ["keep manual note"];
        var refreshed = await wire.Parameters.ResolveAsync(wire.Report,
            new(changed.Form.Values, Changed: ["note"], Defaulted: changed.Form.Defaulted), true, default);
        Assert.AreEqual(expectedBegin, Assert.ContainsSingle(refreshed.Form.Values["beginDate"]));
        Assert.AreEqual(expectedEnd, Assert.ContainsSingle(refreshed.Form.Values["endDate"]));
        Assert.AreEqual(!manualEdit, refreshed.Form.Defaulted.Contains("beginDate"));
        Assert.Contains("endDate", refreshed.Form.Defaulted);
        await wire.Soap.SetAsync("literal-execution", refreshed.ExecutionValues, default);
        Assert.AreSequenceEqual(refreshed.ExecutionValues, SentExecutionValues(wire));
        Assert.Contains(p => p.Name == "beginDate" && p.Value == expectedBegin, SentExecutionValues(wire));
        Assert.Contains(p => p.Name == "endDate" && p.Value == expectedEnd, SentExecutionValues(wire));
    }

    [TestMethod]
    public async Task ServerDateValidChoicesNormalizeConsistentlyWithDefaults()
    {
        using var wire = new ParameterWire(); wire.Handler.Fixture = "dev-date-defaults";
        wire.Handler.Transform = (_, xml) =>
        {
            foreach (var p in xml.Descendants(Management + "ItemParameter"))
            {
                p.Add(new XElement(Management + "ValidValues", new XElement(Management + "ValidValue",
                    new XElement(Management + "Value", p.Element(Management + "DefaultValues")!.Value),
                    new XElement(Management + "Label", "Server date label"))));
            }
        };
        var result = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), true, default);
        Assert.IsTrue(result.Form.CanRun);
        Assert.AreEqual("Server date label", Assert.ContainsSingle(result.Form.Fields[1].SelectedOptions).Label);
        Assert.AreEqual("2026-09-30T23:59:59", (await wire.Parameters.ChoicesAsync(wire.Report, new(result.Form.Values, Defaulted: result.Form.Defaulted), result.Form.Fields[1].Name, default)).Options.Single().Value);
        var incoming = await wire.Parameters.ResolveAsync(wire.Report,
            new(new() { ["beginDate"] = ["9/1/2026 12:00:00 AM"], ["endDate"] = ["9/30/2026 11:59:59 PM"] }), true, default);
        Assert.IsTrue(incoming.Form.CanRun);
        await wire.Soap.SetAsync("literal-execution", incoming.ExecutionValues, default);
        Assert.AreSequenceEqual(new[] { new ParameterValue("beginDate", "2026-09-01T00:00:00"), new("endDate", "2026-09-30T23:59:59") }, SentExecutionValues(wire));
    }

    [TestMethod]
    public async Task SelectedChoicesCarryLabelsOutsideTheFirstPage()
    {
        using var h = new Harness();
        var result = await h.Parameters.ResolveAsync(await h.Report("Circulation By Workstation"),
            new(new() { ["library"] = ["1"], ["workstations"] = ["3500"] }), true, default);
        var field = result.Form.Fields.Single(f => f.Name == "workstations");
        Assert.IsEmpty(field.Options);
        Assert.DoesNotContain(o => o.Value == "3500", field.Options);
        var json = JsonSerializer.SerializeToElement(field, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.AreEqual("Synthetic workstation 3500", json.GetProperty("selectedOptions")[0].GetProperty("label").GetString());
    }

    [TestMethod]
    public async Task MissingDefaultAndExplicitClearAreDistinctFromNullAndBlankDefaults()
    {
        using var wire = new ParameterWire();
        wire.Handler.Transform = (_, xml) => xml.Descendants(Management + "ItemParameter").First().Element(Management + "DefaultValues")!.Remove();
        var noDefault = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), false, default);
        Assert.IsEmpty(noDefault.Form.Values["branch"]); Assert.IsFalse(noDefault.Form.CanRun);
        Assert.IsNull(Assert.ContainsSingle(noDefault.Form.Values["note"]));
        Assert.AreEqual("", Assert.ContainsSingle(noDefault.Form.Values["blank"]));
        wire.Handler.Transform = null;
        var cleared = await wire.Parameters.ResolveAsync(wire.Report, new(new() { ["branch"] = [] }, true), false, default);
        Assert.IsEmpty(cleared.Form.Values["branch"]);
    }

    [TestMethod]
    public async Task LiteralMultiLevelAndMultiParentDefaultsWaitForCurrentContextAndReachSetExecutionParameters()
    {
        using var wire = new ParameterWire(); wire.Handler.Fixture = "cascade-defaults";
        wire.Handler.Transform = (request, xml) =>
        {
            var values = request.Descendants(Management + "ParameterValue").Select(p => p.Element(Management + "Name")!.Value).ToHashSet();
            foreach (var p in xml.Descendants(Management + "ItemParameter"))
            {
                if (p.Element(Management + "Dependencies")?.Elements().Any(d => !values.Contains(d.Value)) == true)
                {
                    p.Element(Management + "DefaultValues")?.Remove();
                    p.Element(Management + "ValidValues")?.Remove();
                    p.Element(Management + "ParameterStateName")!.Value = "HasOutstandingDependencies";
                }
            }
        };
        var resolved = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), true, default);
        Assert.IsTrue(resolved.Form.CanRun);
        Assert.AreSequenceEqual(new[] { "north", "shared" }, resolved.Form.Values["child"]);
        Assert.AreEqual("north-team", Assert.ContainsSingle(resolved.Form.Values["sibling"]));
        Assert.AreEqual("leaf", Assert.ContainsSingle(resolved.Form.Values["leaf"]));
        Assert.Contains(p => p.Name == "internal" && p.Value == "north-internal", resolved.ExecutionValues);
        Assert.AreEqual(4, wire.Handler.Requests.Count);
        Assert.DoesNotContain(n => n.Value == "child", wire.Handler.Requests[1].Descendants(Management + "Name"));
        Assert.Contains(p => p.Element(Management + "Name")!.Value == "child", wire.Handler.Requests[2].Descendants(Management + "ParameterValue"));
        await wire.Soap.SetAsync("literal-execution", resolved.ExecutionValues, default);
        var sent = wire.Handler.Requests.Last().Descendants(Execution + "ParameterValue").Select(p =>
            new ParameterValue(p.Element(Execution + "Name")!.Value, p.Element(Execution + "Value")?.Value)).ToArray();
        Assert.AreSequenceEqual(resolved.ExecutionValues, sent);
    }

    [TestMethod]
    public async Task ParentEditsPreserveValidChildrenAndUnrelatedSelectionsButInitializeInvalidatedChildren()
    {
        using var h = new Harness(); var report = await h.Report();
        var input = Harness.Inputs("2", "true", ["2-on-7"]) with { Changed = ["library"] };
        input.Values!["note"] = ["keep my note"];
        input.Values["material"] = [];
        var resolved = await h.Parameters.ResolveAsync(report, input, false, default);
        Assert.AreEqual("2-on-7", Assert.ContainsSingle(resolved.Form.Values["collections"]));
        Assert.AreEqual("keep my note", Assert.ContainsSingle(resolved.Form.Values["note"]));
        Assert.IsEmpty(resolved.Form.Values["material"]);
        input.Values["collections"] = [];
        resolved = await h.Parameters.ResolveAsync(report, input, false, default);
        Assert.AreEqual("2-on-1", Assert.ContainsSingle(resolved.Form.Values["collections"]));
        var clearedChild = input with { Changed = ["collections"] };
        resolved = await h.Parameters.ResolveAsync(report, clearedChild, false, default);
        Assert.IsEmpty(resolved.Form.Values["collections"]);
        Assert.IsFalse(resolved.Form.CanRun);
    }

    [TestMethod]
    public async Task RefreshedSelectionsAreExactlyTheValuesSentForExecutionAndOptionSearchUsesNoExtraMetadataCall()
    {
        using var h = new Harness(); var report = await h.Report();
        var displayed = await h.Parameters.ResolveAsync(report, Harness.Inputs("3", "false", ["1-off-1"]), false, default);
        Assert.IsTrue(displayed.Form.CanRun);
        await h.Execution.RunAsync("owner", report.Id, new(displayed.Form.Values), default);
        var sent = h.Mock.Observations.Last(o => o.Operation == "SetExecutionParameters").Request.Descendants(Execution + "ParameterValue");
        foreach (var field in displayed.Form.Fields)
        {
            Assert.AreSequenceEqual(field.Selected, sent.Where(v => v.Element(Execution + "Name")!.Value == field.Name).Select(v => v.Element(Execution + "Value")?.Value));
        }
        var before = CatalogCacheTests.Count(h, "GetItemParameters");
        await h.Parameters.ChoicesAsync(report, new(displayed.Form.Values), "collections", default);
        Assert.AreEqual(2, CatalogCacheTests.Count(h, "GetItemParameters") - before);
    }

    [TestMethod]
    public async Task NonConvergingMetadataStopsAtTheFixedPointBudget()
    {
        using var wire = new ParameterWire();
        wire.Handler.Transform = (_, xml) =>
        {
            var parameters = xml.Descendants(Management + "Parameters").Single();
            parameters.Elements().Skip(1).Remove();
            var p = parameters.Elements().Single();
            var value = wire.Handler.Requests.Count % 2 == 0 ? "22" : "21";
            p.Element(Management + "DefaultValues")!.Element(Management + "Value")!.Value = value;
            p.Element(Management + "ValidValues")!.Descendants(Management + "Value").Single().Value = value;
        };
        Assert.AreEqual("query", (await Assert.ThrowsExactlyAsync<PortalException>(() => wire.Parameters.ResolveAsync(wire.Report, new(null, true), false, default))).Code);
        Assert.AreEqual(5, wire.Handler.Requests.Count);
    }

    [TestMethod]
    public async Task QueryDefaultsUseSuppliedParentsEvenWhenTheOldDefaultIsStillAnAvailableChoice()
    {
        using var wire = new ParameterWire(); wire.Handler.Fixture = "cascade-defaults";
        wire.Handler.Transform = (request, xml) =>
        {
            if (!request.Descendants(Management + "ParameterValue").Any(p => p.Element(Management + "Name")!.Value == "branch" && p.Element(Management + "Value")!.Value == "2")) { return; }
            foreach (var p in xml.Descendants(Management + "ItemParameter"))
            {
                var name = p.Element(Management + "Name")!.Value;
                if (name is not ("child" or "sibling" or "internal")) { continue; }
                var value = name == "child" ? "south" : name == "sibling" ? "south-team" : "south-internal";
                p.Element(Management + "DefaultValues")!.Elements().First().Value = value;
                p.Element(Management + "ValidValues")?.Add(new XElement(Management + "ValidValue",
                    new XElement(Management + "Label", "South"), new XElement(Management + "Value", value)));
            }
        };
        var result = await wire.Parameters.ResolveAsync(wire.Report, new(new() { ["branch"] = ["2"], ["flag"] = ["false"] }, true), true, default);
        Assert.AreSequenceEqual(new[] { "south", "shared" }, result.Form.Values["child"]);
        Assert.AreEqual("south-team", Assert.ContainsSingle(result.Form.Values["sibling"]));
        Assert.Contains(p => p.Name == "internal" && p.Value == "south-internal", result.ExecutionValues);
        var initial = await wire.Parameters.ResolveAsync(wire.Report, new(null, true), false, default);
        initial.Form.Values["branch"] = ["2"];
        var followDefault = await wire.Parameters.ResolveAsync(wire.Report,
            new(initial.Form.Values, Changed: ["branch"], Defaulted: initial.Form.Defaulted), false, default);
        Assert.AreSequenceEqual(new[] { "south", "shared" }, followDefault.Form.Values["child"]);
        Assert.Contains("child", followDefault.Form.Defaulted);
        var userSelected = await wire.Parameters.ResolveAsync(wire.Report,
            new(initial.Form.Values, Changed: ["branch"], Defaulted: initial.Form.Defaulted.Where(n => n != "child").ToArray()), false, default);
        Assert.AreSequenceEqual(new[] { "north", "shared" }, userSelected.Form.Values["child"]);
        Assert.DoesNotContain("child", userSelected.Form.Defaulted);
    }

    [TestMethod]
    public async Task ShowcaseDefaultsAndHiddenQueryDefaultsSurviveParentEditsAndExecution()
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var initial = await h.Parameters.ResolveAsync(report, new(null, true), false, default);
        Assert.IsTrue(initial.Form.CanRun);
        Assert.AreSequenceEqual(new[] { "3500", "4192" }, initial.Form.Values["workstations"]);
        Assert.AreSequenceEqual(new[] { "First entry", "Second entry" }, initial.Form.Values["lines"]);
        initial.Form.Values["branch"] = ["2"];
        initial.Form.Values["lines"] = ["User entry", "Other entry"];
        var changed = await h.Parameters.ResolveAsync(report, new(initial.Form.Values, Changed: ["branch"],
            Defaulted: initial.Form.Defaulted.Where(n => n != "lines").ToArray()), false, default);
        Assert.IsTrue(changed.Form.CanRun);
        Assert.AreEqual("2-false", Assert.ContainsSingle(changed.Form.Values["child"]));
        Assert.AreEqual("Branch 2", Assert.ContainsSingle(changed.Form.Values["branchNote"]));
        Assert.Contains(p => p.Name == "internal" && p.Value == "internal-2", changed.ExecutionValues);
        await h.Execution.RunAsync("owner", report.Id, new(changed.Form.Values), default);
        var sent = h.Mock.Observations.Last(p => p.Operation == "SetExecutionParameters").Request.Descendants(Execution + "ParameterValue").ToArray();
        Assert.Contains(p => p.Element(Execution + "Name")!.Value == "internal" && p.Element(Execution + "Value")!.Value == "internal-2", sent);
        Assert.AreSequenceEqual(new[] { "User entry", "Other entry" }, sent.Where(p => p.Element(Execution + "Name")!.Value == "lines").Select(p => p.Element(Execution + "Value")!.Value));
    }

    [TestMethod]
    [DataRow("internalMode")]
    [DataRow("unknown")]
    [DataRow(null)]
    public async Task StateHintsRejectHiddenUnknownAndNullNames(string? name)
    {
        using var h = new Harness(); var report = await h.Report();
        foreach (var input in new[] { Harness.Inputs() with { Changed = [name!] }, Harness.Inputs() with { Defaulted = [name!] } })
        {
            Assert.AreEqual("values", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Parameters.ResolveAsync(report, input, true, default))).Code);
        }
        Assert.DoesNotContain(o => o.Operation == "LoadReport", h.Mock.Observations);
    }

    private static XElement NoteParameter() => new(Management + "ItemParameter", new XElement(Management + "Name", "note"),
        new XElement(Management + "ParameterTypeName", "String"), new XElement(Management + "PromptUser", "true"),
        new XElement(Management + "DefaultValues", new XElement(Management + "Value", "unrelated note")),
        new XElement(Management + "ParameterStateName", "HasValidValue"));

    private static ParameterValue[] SentExecutionValues(ParameterWire wire) => wire.Handler.Requests.Last()
        .Descendants(Execution + "ParameterValue").Select(p => new ParameterValue(p.Element(Execution + "Name")!.Value,
            p.Element(Execution + "Value")?.Value)).ToArray();

    private sealed class ParameterWire : IDisposable
    {
        public WireHandler Handler { get; } = new();
        private readonly HttpClient _http;
        private readonly SoapTransport _transport;
        public ParameterService Parameters { get; }
        public SsrsClient Soap { get; }
        public CatalogReport Report { get; }
        public ParameterWire()
        {
            var options = new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer", AllowedRoots = ["/Training"], ReportAccessPolicy = "GlobalBlocklist" };
            _http = new HttpClient(Handler);
            _transport = new SoapTransport(_http, options, new CaptureLogger<SoapTransport>());
            Soap = new SsrsClient(_transport, options);
            Parameters = new ParameterService(Soap, options);
            Report = new("opaque", "Defaults", "/Training/Defaults", PathPolicy.Identity(options));
        }
        public void Dispose() { _transport.Dispose(); _http.Dispose(); }
    }

    private sealed class WireHandler : HttpMessageHandler
    {
        public List<XDocument> Requests { get; } = [];
        public string Fixture { get; set; } = "parameter-defaults";
        public Action<XDocument, XDocument>? Transform { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var sent = XDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Requests.Add(sent);
            var setting = sent.Descendants(Execution + "SetExecutionParameters").Any();
            var xml = XDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures",
                (setting ? "set-execution" : Fixture) + ".xml"), ct));
            if (!setting) { Transform?.Invoke(sent, xml); }
            return new(HttpStatusCode.OK) { Content = new StringContent(xml.ToString(), Encoding.UTF8, "text/xml") };
        }
    }
}
