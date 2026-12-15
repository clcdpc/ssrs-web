# Application-managed subscriptions

[Operations](README.md) · [Local setup](#local-development-initialization) · [IIS provisioning](#deployed-host-subscription-provisioning) · [Maintenance](#upgrades-and-maintenance) · [Delivery incidents](#execution-links-and-delivery-outcomes) · [Revocation](#revocation-and-inspection) · [Rollback](#rollback-and-dev-acceptance)

Leave `Subscriptions:Enabled=false` until provisioning is complete. Reports remain available without subscription SQL or Postmark. Enabling starts Hangfire inside the portal and can send real email, including eligible missed work. Use an isolated database, approved sender and controlled recipients for tests. Attachments are readable without portal authentication. The application keeps no output archive. [Execution guarantees](../behavior/subscriptions.md)

## Local Development initialization

1. Complete [local DEV setup](../../README.md#run-locally-against-dev-ssrs). Use a dedicated empty local `SsrsWeb` database and the Windows identity that runs the portal. Have a migration administrator run [001-Subscriptions.sql](../../scripts/subscriptions/001-Subscriptions.sql) in that database. The application never installs the application schema.
2. Choose one Hangfire installation method.
   - **Manual** — run [002-Hangfire.sql](../../scripts/subscriptions/002-Hangfire.sql) and then [003-SubscriptionPermissions.sql](../../scripts/subscriptions/003-SubscriptionPermissions.sql) as administrator in the same database. Assign the local user's database principal to `SsrsSubscriptionRuntime`.
   - **Development bootstrap** — only for a missing Hangfire version table or row. A database owner can initialize an isolated local database. Otherwise arrange application runtime access and database `CREATE SCHEMA` and `CREATE TABLE`, plus permission to alter an existing `HangFire` schema owned by another principal. After installation, have the administrator run 003 and assign the runtime role before switching to a least-privilege user. Keep deployed workers separate from setup identities.
3. Fill in the protected [settings](#configuration-bounds-and-scheduling) with your local SQL connection, HTTPS portal origin, sender, stream and token. Enable and [start the portal](../../README.md#run-locally-against-dev-ssrs). Expect application version 3 and Hangfire version 9. Subsequent starts need no DDL. Other versioned schemas require administrator migration even in Development.

SQL connection errors identify the stage and retain `SqlException` as `InnerException` for Visual Studio inspection. Schema errors identify the object and expected/observed versions. SELECT/install permission errors explain required access and manual alternatives. Protected SQL logs are administrator information; messages omit connection strings and provider tokens. Failed checks or installation stop startup before workers or recurring registration start.

## Deployed-host subscription provisioning

Use this for DEV and Production. Both use `Production` and require administrator installation of both schemas. For an enabled older installation, first follow [upgrade precautions](#upgrades-and-maintenance).

1. Obtain Actions artifact `ssrs-web-administrative-setup-<run>-<attempt>` from the [release producer](../../.github/workflows/release.yml) for the reviewed commit. Extract the Actions download, then `administrative-setup.zip` into a protected directory. Before first deployment or after artifact expiry, [generate and test the archive](../verification.md#packaging-and-repository-checks) at the approved commit. Match `setup-manifest.json` to that SHA and verify the file hashes. Obtain separate execution authorization.
2. As SQL migration administrator, create the dedicated `SsrsWeb` database if absent. Arrange backups, recovery, TLS and the IIS AD login and database user. From the extracted directory with PowerShell 7 and `sqlcmd` on PATH, run the following under integrated administrative authentication. Stop on any error.

   ```powershell
   $sqlServer = Read-Host 'Approved SQL Server hostname or instance'
   pwsh -NoProfile -File ./Database/Initialize-Subscriptions.ps1 -SqlServer $sqlServer
   if ($LASTEXITCODE -ne 0) { throw 'Do not enable subscriptions.' }
   ```

   Use `-TrustServerCertificate` only for a deliberately trusted server. Alternatively, run `Database/001-Subscriptions.sql`, `Database/002-Hangfire.sql` and `Database/003-SubscriptionPermissions.sql` in order in SSMS against `SsrsWeb`. [Installer provenance](../../scripts/subscriptions/vendor/hangfire/README.md)

3. In `SsrsWeb` verify one application row at version 3 and one Hangfire row at version 9. Assign the worker database user to `SsrsSubscriptionRuntime` and a separate operator to `SsrsSubscriptionAdministrator`. Keep migration rights separate. Neither role needs `db_owner`.

   ```sql
   SELECT [Version] FROM [subscriptions].[SchemaVersion] WHERE [Id] = 1;
   SELECT [Version] FROM [HangFire].[Schema];
   ```

4. Merge the `Subscriptions` section of the [example](../../src/SsrsPortal/application.Example.json) into the [protected configuration](README.md#external-configuration-provisioning). Keep it disabled. Set the [connection, public origin and Postmark values](#configuration-bounds-and-scheduling). Verify sender/domain and transactional stream, SQL access, outbound TLS to `https://api.postmarkapp.com/email` and existing Entra and SSRS connectivity.
5. Verify in-process hosting, .NET 10 Hosting Bundle and `Web-AppInit`. Check canonical IIS `warmup.dll` registration and the effective site module without type or precondition. Verify AlwaysRunning, preload, initialization after restart, idle timeout zero, 90-second pool shutdown and locked 60-second ANCM shutdown. Fresh commissioning supplies these settings. For an existing host see [IIS maintenance](#upgrades-and-maintenance).
6. Enable subscriptions. Keep a new site and pool stopped with automatic startup disabled through [Validate and first deployment](../clc-deployment.md#7-validate-the-deployment-host). On a running compatible deployment, recycle the pool. Check protected ProgramData logs and Event Viewer for schema or Hangfire startup failures. Verify preload on restart without an interactive user and complete [delivery acceptance](#rollback-and-dev-acceptance).

## Upgrades and maintenance

- **Enabled schema 1 or 2** — stop and drain every process sharing the queue, including overlapping workers. Back up the database. Run the matching administrative setup, preserve queued jobs and history, then deploy the schema-3 build. Only restart compatible workers. [Migration and job compatibility](../behavior/subscriptions.md#schema-and-worker-startup)
- **Planned interruption** — pause or disable subscriptions before maintenance if delivery must stop. Drain all workers. Avoid unnecessary scheduled recycles. Test stop, deployment, recycle and cold start with running work. Worker limits apply per instance.
- **Existing IIS settings** — during approved maintenance, use elevated PowerShell in the extracted setup root with the site and pool names from `Deployment\host.json`. The helper sets pool lifecycle, preload and initialization after restart. Verify the locked ANCM setting separately under [IIS policy](README.md#host-setup).

```powershell
$siteName = Read-Host 'Recorded IIS site'
$applicationPool = Read-Host 'Recorded IIS pool'
pwsh -NoProfile -File ./Operations/Configure-SubscriptionIis.ps1 -SiteName $siteName -ApplicationPool $applicationPool
if ($LASTEXITCODE -ne 0) { throw 'Inspect IIS before continuing.' }
```

The administrative ZIP contains the database scripts, IIS helper, Hangfire licenses and attribution under `Database/Licenses/Hangfire` and project LICENSE and COPYRIGHT.md under `Database/Licenses/Project`. It preserves SQL bytes and includes no operational JSON or credentials. [Archive builder](../../scripts/release/New-SubscriptionSetupArtifact.ps1)

## Configuration bounds and scheduling

Use these keys under `Subscriptions` in the protected file. [Validator](../../src/SsrsPortal/Subscriptions/SubscriptionModels.cs)

| Key | Value when enabled |
| --- | --- |
| `ConnectionString` | Require `Initial Catalog` (Database) `SsrsWeb`. Replace the example host in `Server=sql.example.invalid;Database=SsrsWeb;Integrated Security=true;Encrypt=true;TrustServerCertificate=false`. Use the actual Windows identity. |
| `PortalBaseUrl` | Public HTTPS origin without credentials, additional path, query or fragment |
| `PostmarkServerToken`, `From` | Protected nonblank server token and verified plain sender email |
| `MessageStream` | `outbound` by default, nonblank, up to 100 characters. No control characters in stream or token. |
| `Workers` | 2 (1–8) |
| `ExecutionSeconds` | 600 (30–3,600) |
| `DeliverySeconds` | 60 (5–120) |
| `MaxRecipients` | 20 (1–50 unique addresses). At least one To address. To wins duplicates, then Cc, then Bcc. |
| `MaxSubscriptionsPerOwner` | 100 (1–1,000) |
| `MaxAttachmentBytes` | 6,291,456 (1,024–6,291,456) |
| `MaxAttempts` | 3 (1–5) |

### SQL permissions and TLS

The runtime role grants schema and owner reads, `TouchOwner` execution, SELECT/INSERT/UPDATE for definitions and executions and Hangfire DML. It grants no DDL, revocation, reinstatement or direct owner/audit/schema-version changes. Check for additional inherited permissions.

Integrated SQL credentials use the existing AD pool identity. Enabled configuration requires `Encrypt=Mandatory/Strict`; it rejects SQL credentials, local attach/user instances and persisted security information. `TrustServerCertificate=false` validates the certificate. `true` is accepted in every environment for deliberately trusted infrastructure/self-signed certificates. **`Encrypt=Strict` always validates the certificate. This allowance does not relax the read-only SQL monitor's certificate requirements.**

### Schedule behavior

Schedule definitions are independent of Hangfire job IDs. Options include one-time runs, elapsed intervals (5–10,080 minutes), daily (every 1–366 days), selected weekdays (every 1–52 weeks), selected month days or relative weekdays (first through fourth or last, every 1–12 months), and five-field [Cronos cron](https://github.com/HangfireIO/Cronos).

Weekly groups start Sunday, anchored to the start week. Monthly groups anchor to the start month; absent day 31 is skipped. Start and optional end are inclusive local wall times in the selected zone. Eastern (`America/New_York`) is the default.

Calendar schedules move a DST gap to the first valid minute. Ambiguous wall times run once, at the earlier UTC instant. Elapsed intervals preserve elapsed minutes through both transitions. Advanced cron follows Cronos's DST semantics, which can differ from calendar schedules. Calendar intervals are not disguised as cron strings.

Set a minute-aligned start in 2000–2099 and an optional end no earlier than the start, through 2100. After an outage expect only the latest eligible missed occurrence. Pause cancels pending work. Resume starts from now with possible one-time catch-up. [Editing, claim expiry and dispatch recovery](../behavior/subscriptions.md#occurrences-claims-and-recovery)

## Execution, links and delivery outcomes

Link and combined delivery check the portal's encoded byte limits and round-trip the resolved inputs through the report link parser at creation, editing, resumption and execution. If a dynamic default fits the byte limits but cannot be reproduced, the execution fails before rendering or delivery with diagnostic `report-link-inputs`. Choose fewer or shorter inputs, or attachment-only delivery. Remove the former `Subscriptions:MaxLinkCharacters` setting before upgrading. [Report link hosting and migration](README.md#report-link-hosting)

Links use permanent portal catalog routes, effective visible inputs, case-sensitive repeated keys, null suffixes and URL encoding. Opening them runs fresh data and requires normal Entra/catalog authorization. SSRS metadata cannot distinguish literal hidden defaults from expressions. Any hidden effective input therefore disables link/both delivery with feedback; attachment-only remains available. Oversized/unrepresentable links fail before send, including defaults that grow after creation.

Attachment recipients need no portal authentication to open delivered bytes. Output stays only in bounded processing memory, never archived in SQL or on disk.

Inspect the execution status and diagnostic together.

- **Pending** or **Running**.
- **Delivered** means Postmark accepted the message. Inbox delivery and later bounces remain unverified.
- **Failed** means no confirmed delivery and no automatic attempt remaining.
- **Unknown** means the provider may have accepted it.
- **Skipped**.

Known pre-send transient failures and explicit HTTP 429 rejections retry with bounded exponential backoff (2 and 4 minutes at the default attempt limit, then 8 and 16 if configured), up to `MaxAttempts`. Uncertain transport failures, malformed/oversized success replies, server failures and interrupted sends are **Unknown and never automatically resent**.

The send marker commits before HTTP. Even a crash immediately before HTTP can conservatively leave Unknown, favoring duplicate prevention over automatic recovery. Inspect provider activity manually using the stored MessageID, where confirmed, or execution metadata. Resolve the cause before creating a deliberate new occurrence. **Never reset send markers or blindly retry Unknown rows.**

## Revocation and inspection

To remove a tenant, stop or drain every worker sharing the subscription queue, including old IIS processes in an overlapping recycle. Each process loads the allowlist at startup and can still deliver under its previous configuration until it stops. Remove the tenant GUID from `Entra:AllowedTenantIds` in the protected `application.json`. Restart only when the new allowlist contains at least one approved tenant.

For `owner-tenant-not-authorized` expect Failed without retry. Existing send markers still recover as Unknown. Definitions and history remain intact.

### Revoke an owner

Use the separate SQL operator identity in `SsrsSubscriptionAdministrator` against `SsrsWeb`. Replace both sample IDs with the approved tenant and user object GUIDs and supply the incident reason. Removing an interactive role alone does not revoke scheduled work.

```sql
EXEC [dbo].[RevokeSubscriptionsForEntraUser]
    @TenantId='00000000-0000-0000-0000-000000000001',
    @UserObjectId='00000000-0000-0000-0000-000000000011',
    @Reason=N'Approved administrative revocation';
SELECT [TenantId],[UserObjectId],[Revoked],[UpdatedUtc] FROM [subscriptions].[Owner];
SELECT [TenantId],[UserObjectId],[Enabled],[NextDueUtc] FROM [subscriptions].[Subscription];
SELECT TOP(100) [Id],[SubscriptionId],[OccurrenceUtc],[Status],[Attempts],[Diagnostic],[ProviderMessageId]
FROM [subscriptions].[Execution] ORDER BY [OccurrenceUtc] DESC;
SELECT TOP(100) * FROM [subscriptions].[OwnerAudit] ORDER BY [Id] DESC;
```

Confirm `Revoked=1`, disabled subscriptions, skipped pending work and an audit row. A successful call records an audit even before the first subscription. Revocation waits for admitted sends and cannot recall accepted messages. A lock or timeout error means completion is unconfirmed. Inspect the audit and retry as needed. [Owner gate and worker checks](../behavior/subscriptions.md#authorization-and-report-preparation)

### Reinstate only after separate approval

Replace the IDs and reason again. Verify the updated owner and audit row. The owner must explicitly resume paused subscriptions.

```sql
EXEC [dbo].[ReinstateSubscriptionsForEntraUser]
    @TenantId='00000000-0000-0000-0000-000000000001',
    @UserObjectId='00000000-0000-0000-0000-000000000011',
    @Reason=N'Approved reinstatement';
```

Authorized SQL operators can inspect `[HangFire].[Server]`, `[HangFire].[JobQueue]`, `[HangFire].[Job]` and `[HangFire].[State]` alongside application execution IDs. Do not edit Hangfire tables to resolve delivery ambiguity.

Back up definition, owner, audit and history tables with the database. History stores diagnostics, not output. Apply organizational retention through a reviewed future migration; this version does not destructively purge subscription/audit history.

## Rollback and DEV acceptance

Before rollback, set `Enabled=false` in the protected external file. Drain and stop all instances using the previous settings. For an unresolved cutover, follow [explicit application-file recovery](troubleshooting.md#deployment-failure-and-explicit-recovery). For an already successful release use a new qualified version. Preserve the database and backups. There is no down migration. Disabled hosts do not process lingering Hangfire work.

The IIS toolkit restores managed application files only. It does not roll back the `SsrsWeb` or `HangFire` schemas/data, Postmark deliveries, external configuration or Data Protection keys. Back up subscription SQL state, configuration and keys through their separate infrastructure procedures; the planned DEV `Restore-ClcIisDeployment` check verifies application-file recovery.

Reenabling reuses durable state, catches up only the latest missed occurrence, and never automatically resends Unknown. Reenable only an application matching application schema 3 and Hangfire schema 9.

Before declaring DEV acceptance, use the separate administrator-managed setup artifact and verify:

1. Migrations, TLS and least-privilege runtime/operator roles on dedicated DEV `SsrsWeb`. Confirm Hangfire version 9, application schema 3, restart persistence and no production runtime DDL.
2. Actual IIS identity and enabled startup configuration. Exercise query-default dates; explicit, null, blank, multiselect and cascading parameters; hidden-input restrictions; all delivery modes/formats; recipient normalization; attachments; and canonical links under real authentication.
3. Schedules in the selected zone and across DST; pause/resume/edit; recycle/stop/restart without an interactive user; latest missed occurrence recovery; and multiple instances, if deployed.
4. Revocation during rendering and provider acceptance; reinstatement while paused; transient rejection retries; and ambiguous outcomes that stay Unknown and are never automatically resent.
5. Bounded logs with codes/IDs but no output, parameter/recipient content, tokens or provider secrets. Verify durable history, owner audit and rollback preserving definitions/backups.

SQL integration suites use GUID-named isolated local databases, never operational `SsrsWeb`. Without required Windows/local-SQL access, cases are **skipped or inconclusive, not passing**. Mock delivery and synthetic SQL do not prove live SSRS, IIS, Postmark delivery or inbox receipt.
