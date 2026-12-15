# SQL catalog monitor

[Operations](README.md) · [Settings](#settings) · [Poll failures](#polling-invalidation-and-recovery) · [Query and qualification](../behavior/catalog-monitor.md)

Leave `CatalogMonitor:Enabled=false` for [time-based refresh](README.md#catalog-cache-operations). The optional monitor requests metadata refreshes only. SOAP supplies metadata and SSRS executes reports. Install no database, SQL Agent job, trigger, view or stored procedure. Never change the SSRS schema.

## Enable or upgrade monitoring

**Before enabling**, have the DBA verify SQL Server 2016 or newer, the `ReportServer` [schema and fixed query](../behavior/catalog-monitor.md#verified-development-schema-and-fixed-query), [read-only grants](#read-only-permissions) and trusted SQL TLS under the IIS identity. After SSRS upgrades repeat qualification. Stop on schema drift until maintainers review the query and tests.

1. Require a successful [unmodified query check](../behavior/catalog-monitor.md#consistency-limits-and-manual-ssms-execution) in approved DEV. Verify both result sets and contention under load. Serializable reads can block writers. **This live check remains open.**
2. Merge the [settings](#settings) into protected `Config\application.json` with the approved SQL hostname and port. Set `Enabled=true`.
3. For a running portal [recycle the pool](README.md#protecting-and-changing-configuration). For first deployment keep IIS stopped through [validation](releases.md#validate-the-host). Check startup after deployment. Complete [DEV change tests](../live-acceptance.md#sql-catalog-monitor) before rollout.

## Check or disable monitoring

- **Check** — in [Logs](troubleshooting.md#persistent-file-logging) expect `SQL catalog monitor started` then `SQL catalog snapshot completed` with rows, bytes and duration. Look for `Baseline` on a clean first read and `Unchanged` on an identical poll.
- **Disable** — set `CatalogMonitor:Enabled=false`, recycle and look for `SQL catalog monitoring is disabled`. Confirm normal request-driven browsing.

## Polling, invalidation and recovery

1. Check the logged stage and category. For SQL verify schema, permissions, certificate trust, row limits and timeouts. For SOAP check [catalog diagnostics](README.md#visibility-changes-and-diagnosis).
2. Correct the cause. A failed poll leaves the catalog state unknown. Expect time-based fallback after SQL failure. A failed SOAP refresh can block new resolutions.
3. Verify `SQL catalog change reconciled through SOAP` and subsequent completed snapshots. [Polling and reconciliation rules](../behavior/catalog-monitor.md#polling-invalidation-and-recovery)

## Read-only permissions

An authorized DBA must map the application's Windows service account through established procedures. Minimum permissions are `CONNECT` to `ReportServer` and `SELECT` on `[ReportServer].[dbo].[Catalog]` and `[ReportServer].[dbo].[DataSource]`. These also expose enough metadata for the optional diagnostic. The production query needs no `VIEW DEFINITION`. SOAP permissions remain separate; SQL access cannot authorize reports.

Grants are database-scoped. `GRANT ... ON OBJECT::` does not accept three-part names. The DBA must grant permissions in `ReportServer` using established tools. These instructions execute no grants; startup requires no permission changes. Do not grant write, DDL, decryption, `db_datareader`, `db_owner`, server administrator or `RSExecRole` rights.

## Settings

| JSON setting | Default and supported range |
| --- | --- |
| `CatalogMonitor:Enabled` | `false` |
| `CatalogMonitor:IntervalSeconds` | 30 seconds; 5–3,600 |
| `CatalogMonitor:ConnectionString` | Required when enabled; Windows integrated authentication and validated TLS |
| `CatalogMonitor:CommandTimeoutSeconds` | 5 seconds; 1–120 |

Use these placeholder values only as a template.

```json
{
  "CatalogMonitor": {
    "Enabled": true,
    "IntervalSeconds": 30,
    "CommandTimeoutSeconds": 5,
    "ConnectionString": "Server=tcp:<approved-sql-host>,1433;Database=ReportServer;Integrated Security=true;Encrypt=true;TrustServerCertificate=false"
  }
}
```

Use the existing AD service account and protect the external configuration file. SQL usernames/passwords and certificate-validation bypasses are rejected. Use a trusted certificate matching the SQL hostname. Install its issuing/intermediate CA trust on the IIS host. `Encrypt=Mandatory` (`true`) with `TrustServerCertificate=false` validates the certificate. `Strict` also requires TDS 8.0 support. See Microsoft's [SqlClient TLS documentation](https://learn.microsoft.com/en-us/sql/connect/ado-net/encryption-and-certificate-validation?view=sql-server-ver17).

Check both time bounds even when disabled. When enabled supply a database name. The query always targets `ReportServer`.

<a name="verified-development-schema-and-fixed-query"></a>
<a name="consistency-limits-and-manual-ssms-execution"></a>
<a name="sql-driver-compatibility"></a>

[Schema and hash contract](../behavior/catalog-monitor.md#verified-development-schema-and-fixed-query) · [Manual SSMS procedure](../behavior/catalog-monitor.md#consistency-limits-and-manual-ssms-execution) · [SQL driver compatibility](../behavior/catalog-monitor.md#sql-driver-compatibility)
