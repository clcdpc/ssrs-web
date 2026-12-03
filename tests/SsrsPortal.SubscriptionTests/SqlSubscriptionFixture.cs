using System.Reflection;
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
        Admin = $"Server={server};Database=master;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Pooling=false";
    }

    internal static async Task CheckAvailableAsync(Type suite)
    {
        // The required-case manifests depend on MSTest's default method and argument names.
        foreach (var method in suite.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var test = method.GetCustomAttribute<TestMethodAttribute>();
            if (test is null) { continue; }
            var dataSources = method.GetCustomAttributes().OfType<ITestDataSource>();
            if (test.GetType() != typeof(TestMethodAttribute) || test.DisplayName is not null ||
                dataSources.Any(source => source.GetType() != typeof(DataRowAttribute) ||
                    source is not DataRowAttribute { DisplayName: null, ArgumentsDisplayName: null }))
            {
                Assert.Fail($"{suite.Name}.{method.Name} must use the default MSTest method and data row names.");
            }
        }

        if (!OperatingSystem.IsWindows()) { Assert.Inconclusive("The SQL fixture requires a local Windows SQL Server administrator."); }
        // Keep the optional availability probe short. Fixture connections use SqlClient's normal login timeout.
        var probe = new SqlConnectionStringBuilder(Admin);
        if (probe.DataSource == "localhost") { probe.ConnectTimeout = 2; }
        await using var db = new SqlConnection(probe.ConnectionString);
        try { await db.OpenAsync(); }
        catch (SqlException ex) { Assert.Inconclusive($"Local SQL Server unavailable (SQL {ex.Number}): {ex.Message}"); }
        if (await db.ExecuteScalarAsync<int>("SELECT IS_SRVROLEMEMBER('sysadmin');") != 1)
        {
            Assert.Inconclusive("The SQL fixture requires a local administrator to create and drop its isolated databases.");
        }
    }
}
