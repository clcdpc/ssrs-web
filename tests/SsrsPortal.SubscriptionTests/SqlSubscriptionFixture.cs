using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SsrsPortal.SubscriptionTests;

internal static class SqlSubscriptionFixture
{
    internal static string Admin { get; }

    static SqlSubscriptionFixture()
    {
        var id = Environment.GetEnvironmentVariable("SSRS_TEST_LOCALDB_ID");
        var server = string.IsNullOrEmpty(id) ? "localhost" : $@"(localdb)\SsrsWeb_{Guid.ParseExact(id, "N"):N}";
        Admin = $"Server={server};Database=master;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=2;Pooling=false";
    }

    internal static async Task CheckAvailableAsync()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Inconclusive("The SQL fixture requires a local Windows SQL Server administrator."); }
        await using var db = new SqlConnection(Admin);
        try { await db.OpenAsync(); }
        catch (SqlException ex) { Assert.Inconclusive($"Local SQL Server unavailable (SQL {ex.Number}): {ex.Message}"); }
        if (await db.ExecuteScalarAsync<int>("SELECT IS_SRVROLEMEMBER('sysadmin');") != 1)
        {
            Assert.Inconclusive("The SQL fixture requires a local administrator to create and drop its isolated databases.");
        }
    }
}
