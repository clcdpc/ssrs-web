using System.Security.Cryptography;
using System.Text;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

// These tests exercise the byte-framing design with synthetic inputs. They do not
// execute T-SQL or establish compatibility/performance against a live ReportServer.
[TestClass]
public sealed class CatalogMonitorFingerprintTests
{
    private static readonly string[] Fields = ["SubscriptionID", "Name", "Extension", "CredentialRetrieval", "Prompt", "ConnectionString",
        "OriginalConnectionString", "OriginalConnectStringExpressionBased", "UserName", "Password", "Flags", "Version", "DSIDNum"];

    [TestMethod]
    [DataRow("SubscriptionID")]
    [DataRow("Name")]
    [DataRow("Extension")]
    [DataRow("CredentialRetrieval")]
    [DataRow("Prompt")]
    [DataRow("ConnectionString")]
    [DataRow("OriginalConnectionString")]
    [DataRow("OriginalConnectStringExpressionBased")]
    [DataRow("UserName")]
    [DataRow("Password")]
    [DataRow("Flags")]
    [DataRow("Version")]
    [DataRow("DSIDNum")]
    public void EveryKnownConfigurationFieldChangesTheFingerprintAndTriggersCatalogRefresh(string field)
    {
        var values = Fields.Select(Text).ToArray();
        var original = Fingerprint(values);
        values[Array.IndexOf(Fields, field)] = Text("changed synthetic configuration");
        var changed = Fingerprint(values);
        Assert.AreNotEqual(original, changed);
        var item = new SqlCatalogItem(Guid.Parse("8618808d-54cd-4b15-b41e-9f2db8b07444"), MonitorHarness.A, 2, new DateTime(2026, 10, 10), null);
        var source = new SqlDataSource(Guid.Parse("b7c25b56-248b-450d-ad05-91a88182161b"), item.ItemId, null, original);
        var previous = new CatalogSnapshot([item], [source], 10);
        var current = new CatalogSnapshot([item], [source with { Fingerprint = changed }], 10);
        var change = current.ChangesFrom(previous);
        Assert.AreEqual(1, change.DataSourcesChanged);
        Assert.AreEqual(0, change.CatalogItemsChanged);
        Assert.IsTrue(change.Changed);
        Assert.IsFalse(change.ForceRefresh);
    }

    [TestMethod]
    public void NullEmptyAndDifferentFieldPositionsHaveDistinctFrames()
    {
        byte[]?[][] examples = [[null, null], [[], null], [null, []], [[], []], [Text("a"), null], [null, Text("a")]];
        Assert.AreEqual(examples.Length, examples.Select(Fingerprint).Distinct(StringComparer.Ordinal).Count());
        Assert.AreNotEqual(Fingerprint([Text("ab"), Text("c")]), Fingerprint([Text("a"), Text("bc")]));
        Assert.AreNotEqual(Fingerprint([Text("a"), Text("b")]), Fingerprint([Text("b"), Text("a")]));
        // Sentinel-like bytes inside a value cannot be mistaken for field frames.
        Assert.AreNotEqual(Fingerprint([[0x00, 0x01], []]), Fingerprint([[0x00], [0x01]]));
    }

    [TestMethod]
    [DataRow("Prompt")]
    [DataRow("ConnectionString")]
    [DataRow("OriginalConnectionString")]
    [DataRow("UserName")]
    [DataRow("Password")]
    public void LargeTextAndLegacyBinaryInputsKeepChangesBeyondEightThousandBytes(string field)
    {
        var values = new byte[]?[Fields.Length];
        var position = Array.IndexOf(Fields, field);
        var large = field == "Prompt" ? Text(new string('\u03bb', 12000) + "A") : Enumerable.Repeat((byte)0x31, 24001).ToArray();
        Assert.IsTrue(large.Length > 8000);
        values[position] = large;
        var original = Fingerprint(values);
        var changed = (byte[])large.Clone();
        changed[^1] ^= 0x01;
        values[position] = changed;
        Assert.AreNotEqual(original, Fingerprint(values));
        values[position] = large[..8000];
        Assert.AreNotEqual(original, Fingerprint(values));
    }

    [TestMethod]
    public void SyntheticFingerprintIsDeterministicAndHasTheExpectedSha256Width()
    {
        byte[]?[] values = [null, [], Text("synthetic field"), [0x00, 0xff]];
        var fingerprint = Fingerprint(values);
        Assert.AreEqual(64, fingerprint.Length);
        Assert.AreEqual(fingerprint, Fingerprint(values.Select(value => value?.ToArray()).ToArray()));
    }

    private static byte[] Text(string text) => Encoding.Unicode.GetBytes(text);

    private static string Fingerprint(byte[]?[] fields)
    {
        using var outer = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var field in fields)
        {
            outer.AppendData(field == null ? [0x00] : [0x01]);
            if (field != null) { outer.AppendData(SHA256.HashData(field)); }
        }
        return Convert.ToHexString(outer.GetHashAndReset());
    }
}
