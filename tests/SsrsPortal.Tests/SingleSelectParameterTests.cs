using System.Text.Json;
using SsrsPortal.Core;
using SsrsPortal.Soap;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class SingleSelectParameterTests
{
    [TestMethod]
    public async Task StaticAndQueryDefaultsHaveOffPageLabelsWithoutInventingMissingDefaults()
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var form = (await h.Parameters.ResolveAsync(report, new(null, true), false, default)).Form;
        foreach (var (name, count, value, label) in new[]
        {
            ("branch", 152, "152", "Synthetic branch 152"),
            ("workstation", 4192, "3500", "Synthetic workstation 3500")
        })
        {
            var field = form.Fields.Single(f => f.Name == name);
            Assert.IsTrue(field.HasOptions); Assert.IsFalse(field.MultiValue);
            Assert.AreEqual(count, field.OptionCount); Assert.IsEmpty(field.Options);
            Assert.DoesNotContain(o => o.Value == value, field.Options);
            Assert.AreEqual(new OptionValue(value, label), Assert.ContainsSingle(field.SelectedOptions));
            Assert.AreEqual(value, Assert.ContainsSingle(form.Values[name])); Assert.Contains(name, form.Defaulted);
        }
        Assert.IsEmpty(form.Values["required"]);
        Assert.IsEmpty(form.Fields.Single(f => f.Name == "required").SelectedOptions);
        Assert.IsFalse(form.CanRun);
    }

    [TestMethod]
    [DataRow("branch", "cLc TeSt", "21", 152)]
    [DataRow("workstation", "4192", "4192", 4192)]
    public async Task CompleteChoicesKeepCommittedValuesAndLabels(string name, string query, string match, int count)
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        var input = new ParameterInput(form.Values, Defaulted: form.Defaulted);
        var original = form.Values[name].ToArray();
        var choices = await h.Parameters.ChoicesAsync(report, input, name, default);
        Assert.AreEqual(count, choices.Options.Length);
        Assert.AreEqual(match, Assert.ContainsSingle(o => o.Label.Contains(query, StringComparison.OrdinalIgnoreCase), choices.Options).Value);
        Assert.AreEqual(form.Fields.Single(f => f.Name == name).OptionsKey, choices.OptionsKey);
        Assert.AreSequenceEqual(original, input.Values![name]);
        var again = (await h.Parameters.ResolveAsync(report, input, false, default)).Form;
        Assert.AreSequenceEqual(form.Fields.Single(f => f.Name == name).SelectedOptions, again.Fields.Single(f => f.Name == name).SelectedOptions);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("named")]
    public async Task OneValuePerSingleParameterReachesExecutionIncludingDistinctNullAndBlank(string? nullable)
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        form.Values["branch"] = ["21"]; form.Values["required"] = ["a"]; form.Values["nullable"] = [nullable];
        var input = new ParameterInput(form.Values, Changed: ["branch", "required", "nullable"], Defaulted: form.Defaulted);
        var changed = (await h.Parameters.ResolveAsync(report, input, true, default)).Form;
        Assert.AreEqual("21-team", Assert.ContainsSingle(changed.Values["department"]));
        Assert.AreEqual("Keep this note", Assert.ContainsSingle(changed.Values["note"]));
        Assert.DoesNotContain("branch", changed.Defaulted);
        await h.Execution.RunAsync("owner", report.Id, new(changed.Values, Defaulted: changed.Defaulted), default);
        var sent = h.Mock.Observations.Last(o => o.Operation == "SetExecutionParameters").Request.Descendants(SoapTransport.Execution + "ParameterValue").ToArray();
        foreach (var field in changed.Fields)
        {
            var value = Assert.ContainsSingle(p => p.Element(SoapTransport.Execution + "Name")!.Value == field.Name, sent);
            Assert.AreEqual(Assert.ContainsSingle(changed.Values[field.Name]), value.Element(SoapTransport.Execution + "Value")?.Value);
        }
        Assert.AreEqual(nullable == null, sent.Single(p => p.Element(SoapTransport.Execution + "Name")!.Value == "nullable").Element(SoapTransport.Execution + "Value") == null);
    }

    [TestMethod]
    [DataRow("branch")]
    [DataRow("workstation")]
    [DataRow("required")]
    [DataRow("department")]
    public async Task DeliberateClearRemainsEmptyAfterUnrelatedRefreshAndDisablesRun(string name)
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        form.Values["required"] = ["a"]; form.Values[name] = [];
        var cleared = (await h.Parameters.ResolveAsync(report, new(form.Values, Changed: [name], Defaulted: form.Defaulted), false, default)).Form;
        Assert.IsEmpty(cleared.Values[name]); Assert.IsFalse(cleared.CanRun);
        Assert.IsNotNull(cleared.Fields.Single(f => f.Name == name).Error);
        Assert.DoesNotContain(name, cleared.Defaulted);
        cleared.Values["note"] = ["Unrelated edit"];
        var again = (await h.Parameters.ResolveAsync(report, new(cleared.Values, Changed: ["note"], Defaulted: cleared.Defaulted), false, default)).Form;
        Assert.IsEmpty(again.Values[name]); Assert.IsFalse(again.CanRun);
        if (name == "branch") { Assert.IsEmpty(again.Values["department"]); }
    }

    [TestMethod]
    public async Task ValidManualChildSurvivesParentChangeAndStaleDefaultChildIsOmitted()
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        form.Values["branch"] = ["21"];
        var changed = (await h.Parameters.ResolveAsync(report, new(form.Values, Changed: ["branch"], Defaulted: form.Defaulted), false, default)).Form;
        Assert.AreEqual("21-team", Assert.ContainsSingle(changed.Values["department"]));
        Assert.Contains(o =>
            o.Request.Descendants(SoapTransport.Management + "ParameterValue").Any(p => p.Element(SoapTransport.Management + "Name")!.Value == "branch" && p.Element(SoapTransport.Management + "Value")!.Value == "21") &&
            !o.Request.Descendants(SoapTransport.Management + "ParameterValue").Any(p => p.Element(SoapTransport.Management + "Name")!.Value == "department"), h.Mock.Observations.Where(o => o.Operation == "GetItemParameters"));
        changed.Values["department"] = ["shared"];
        var manual = (await h.Parameters.ResolveAsync(report, new(changed.Values, Changed: ["department"], Defaulted: changed.Defaulted), false, default)).Form;
        manual.Values["branch"] = ["22"];
        var again = (await h.Parameters.ResolveAsync(report, new(manual.Values, Changed: ["branch"], Defaulted: manual.Defaulted), false, default)).Form;
        Assert.AreEqual("shared", Assert.ContainsSingle(again.Values["department"]));
    }

    [TestMethod]
    public async Task MultipleValuesForSingleParameterRemainRejectedBeforeExecution()
    {
        using var h = new Harness(); var report = await h.Report("Single Choice Showcase");
        var form = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        form.Values["required"] = ["a"]; form.Values["branch"] = ["21", "22"];
        var error = await Assert.ThrowsExactlyAsync<PortalException>(() => h.Execution.RunAsync("owner", report.Id, new(form.Values), default));
        Assert.AreEqual("values", error.Code);
        Assert.DoesNotContain(o => o.Operation is "LoadReport" or "SetExecutionParameters", h.Mock.Observations);
    }

    [TestMethod]
    [DataRow(null, "No value")]
    [DataRow("", "(Blank choice)")]
    [DataRow("null", "Literal null")]
    [DataRow("None", "Literal None value")]
    [DataRow("none-labelled", "None")]
    public async Task SearchableChoicesPreserveTypedValuesLabelsAndSoapDelivery(string? value, string label)
    {
        using var h = new Harness();
        var report = await h.Report("Single Choice Showcase");
        var initial = (await h.Parameters.ResolveAsync(report, new(null), false, default)).Form;
        initial.Values["required"] = ["a"]; initial.Values["nullable"] = [value];
        var form = (await h.Parameters.ResolveAsync(report,
            new(initial.Values, Changed: ["nullable", "required"], Defaulted: initial.Defaulted), false, default)).Form;
        Assert.AreEqual(new OptionValue(value, label), Assert.ContainsSingle(form.Fields.Single(f => f.Name == "nullable").SelectedOptions));
        Assert.AreEqual(value, Assert.ContainsSingle(form.Values["nullable"]));
        var input = new ParameterInput(form.Values, Defaulted: form.Defaulted);
        var choices = await h.Parameters.ChoicesAsync(report, input, "nullable", default);
        Assert.Contains(new OptionValue("", "(Blank choice)"), choices.Options);
        Assert.Contains(new OptionValue("null", "Literal null"), choices.Options);
        Assert.Contains(new OptionValue("None", "Literal None value"), choices.Options);
        Assert.Contains(new OptionValue("none-labelled", "None"), choices.Options);
        // The API keeps [] and [null] distinct independently of display text.
        Assert.AreNotEqual(JsonSerializer.Serialize(Array.Empty<string?>()), JsonSerializer.Serialize(new[] { value }));
        await h.Execution.RunAsync("owner", report.Id, input, default);
        var sent = h.Mock.Observations.Last(o => o.Operation == "SetExecutionParameters").Request
            .Descendants(SoapTransport.Execution + "ParameterValue")
            .Single(p => p.Element(SoapTransport.Execution + "Name")!.Value == "nullable");
        Assert.AreEqual(value, sent.Element(SoapTransport.Execution + "Value")?.Value);
        Assert.AreEqual(value == null, sent.Element(SoapTransport.Execution + "Value") == null);
    }

}
