using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using SsrsPortal.Core;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class HtmlSafetyLayoutTests
{
    private static IDocument Sanitize(string html)
    {
        using var h = new Harness();
        return new HtmlParser().ParseDocument(new HtmlSafety(h.Options).Sanitize(Encoding.UTF8.GetBytes(html), "portal-session", "private-execution", []));
    }

    [TestMethod]
    [DataRow("0", "0")]
    [DataRow("1", "1")]
    [DataRow("3", "3")]
    [DataRow("24", "24")]
    [DataRow("1000", "1000")]
    [DataRow(" 002 ", "2")]
    public void TableSpacingPreservesBoundedUnsignedIntegers(string source, string expected)
    {
        var doc = Sanitize($"<table cellpadding='{source}' cellspacing='{source}'><tr><td>Report</td></tr></table>");
        var table = doc.QuerySelector("table")!;
        Assert.AreEqual(expected, table.GetAttribute("cellpadding"));
        Assert.AreEqual(expected, table.GetAttribute("cellspacing"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("-1")]
    [DataRow("+1")]
    [DataRow("1.5")]
    [DataRow("2px")]
    [DataRow("10%")]
    [DataRow("1e2")]
    [DataRow("0x10")]
    [DataRow("1001")]
    [DataRow("2147483648")]
    [DataRow("00000")]
    [DataRow("NaN")]
    [DataRow("Infinity")]
    [DataRow("\u0662")]
    [DataRow("2\n3")]
    [DataRow("2;background:url(https://untrusted.invalid)")]
    [DataRow("expression(alert(1))")]
    [DataRow("javascript:alert(1)")]
    [DataRow("&quot; onmouseover=&quot;alert(1)")]
    public void InvalidTableSpacingIsDiscardedAndUsesZeroDefault(string source)
    {
        var doc = Sanitize($"<table cellpadding='{source}' cellspacing='{source}'><tr><td>Report</td></tr></table>");
        var table = doc.QuerySelector("table")!;
        Assert.AreEqual("0", table.GetAttribute("cellpadding"));
        Assert.AreEqual("0", table.GetAttribute("cellspacing"));
        Assert.IsEmpty(doc.QuerySelectorAll("[onmouseover],script"));
        Assert.DoesNotContain("untrusted.invalid", doc.DocumentElement!.OuterHtml);
    }

    [TestMethod]
    public void SpacingAttributesAreTableOnlyAndOmittedTablesDefaultToZero()
    {
        var doc = Sanitize("<div cellpadding='5' cellspacing='6'><table><tr cellpadding='2' cellspacing='3'><td cellpadding='8' cellspacing='9'><span cellpadding='1' cellspacing='2'>Value</span><table><tr><td>Nested</td></tr></table></td></tr></table></div>");
        Assert.AreEqual(2, doc.QuerySelectorAll("table").Length);
        foreach (var t in doc.QuerySelectorAll("table"))
        {
            Assert.AreEqual("0", t.GetAttribute("cellpadding"));
            Assert.AreEqual("0", t.GetAttribute("cellspacing"));
        }
        foreach (var t in doc.QuerySelectorAll("[cellpadding],[cellspacing]"))
        {
            Assert.AreEqual("table", t.LocalName);
        }
    }

    [TestMethod]
    [DataRow("cellpadding", "cellspacing")]
    [DataRow("cellspacing", "cellpadding")]
    public void OneOmittedSpacingAttributeDoesNotEraseTheAuthoredAttribute(string authored, string omitted)
    {
        var table = Sanitize($"<table {authored}='7'><tr><td>Report</td></tr></table>").QuerySelector("table")!;
        Assert.AreEqual("7", table.GetAttribute(authored));
        Assert.AreEqual("0", table.GetAttribute(omitted));
    }

    [TestMethod]
    public void IndependentNestedFixturePreservesDimensionsCellStylesAndExplicitFonts()
    {
        var raw = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "holds-ratio-layout.html"));
        var source = new HtmlParser().ParseDocument(raw);
        var doc = Sanitize(raw);
        Assert.AreEqual(5, doc.QuerySelectorAll("table").Length);
        Assert.AreEqual(18, doc.QuerySelectorAll("#column-headings th").Length);
        Assert.AreSequenceEqual(source.QuerySelectorAll("[style]").Select(n => n.GetAttribute("style")),
            doc.QuerySelectorAll("[style]").Select(n => n.GetAttribute("style")));
        Assert.AreEqual("3", doc.QuerySelector("#spacing-sample")!.GetAttribute("cellpadding"));
        Assert.AreEqual("4", doc.QuerySelector("#spacing-sample")!.GetAttribute("cellspacing"));
        Assert.AreEqual("0", doc.QuerySelector("#ssrs-section")!.GetAttribute("cellpadding"));
        Assert.AreEqual("0", doc.QuerySelector("#ssrs-section")!.GetAttribute("cellspacing"));
        Assert.Contains("html{font-family:'Times New Roman',serif;font-size:10pt}", doc.Head!.TextContent);
    }

    [TestMethod]
    public void DocumentFontOverridesSurviveWithoutOtherSourceWrapperAttributes()
    {
        var doc = Sanitize("<html style='font-family:Arial;font-size:11pt;position:fixed' onclick='alert(1)'><head><style>body{font-family:Verdana;font-size:12pt}.special{font-family:Georgia;font-size:14pt}</style></head><body id='source' onload='alert(1)' style='font-family:&quot;Courier New&quot;;font-size:9pt;font-weight:bold;background:url(https://untrusted.invalid);width:100%'><div class='special'>Report</div></body></html>");
        Assert.AreEqual("font-family:Arial;font-size:11pt", doc.DocumentElement!.GetAttribute("style"));
        Assert.AreEqual("font-family:\"Courier New\";font-size:9pt;font-weight:bold", doc.Body!.GetAttribute("style"));
        Assert.IsNull(doc.Body.GetAttribute("id"));
        Assert.IsEmpty(doc.QuerySelectorAll("[onclick],[onload],script"));
        Assert.Contains("body{font-family:Verdana;font-size:12pt}", doc.Body.InnerHtml);
        Assert.Contains(".special{font-family:Georgia;font-size:14pt}", doc.Body.InnerHtml);
        Assert.DoesNotContain("untrusted.invalid", doc.DocumentElement.OuterHtml);
    }

    [TestMethod]
    [DataRow("html")]
    [DataRow("body")]
    public void PrivateExecutionIdInDocumentFontFailsClosed(string tag)
    {
        using var h = new Harness();
        Assert.AreEqual("resource", Assert.ThrowsExactly<PortalException>(() => new HtmlSafety(h.Options).Sanitize(
            Encoding.UTF8.GetBytes($"<{tag} style='font-family:private-execution'>Report</{tag}>"), "portal-session", "private-execution", [])).Code);
    }
}
