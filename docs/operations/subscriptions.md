# Application-managed subscriptions

[Operations](README.md) · [Provision IIS](#deployed-host-subscription-provisioning) · [Upgrade](#upgrades-and-maintenance) · [Investigate delivery](#execution-links-and-delivery-outcomes) · [Revoke access](#revocation-and-inspection) · [Rollback](#rollback) · [Local setup](#local-development-initialization) · [Settings](#configuration-bounds-and-scheduling)

Leave `Subscriptions:Enabled=false` until provisioned. Reports work without SQL delivery or Postmark. **Enabling can send real email**, including missed work. Use an isolated database, approved sender and controlled recipients for tests. Attachments need no portal sign-in. There is no output archive.

## Deployed-host subscription provisioning

On DEV and Production use a migration administrator. Both run in `Production`. For an enabled installation [drain old workers first](#upgrades-and-maintenance).

1. Obtain the [verified setup archive](#setup-archive) for the reviewed commit and separate execution authorization. Create dedicated `SsrsWeb` if absent. Arrange backups, recovery, [TLS](#sql-permissions-and-tls), the AD worker login and database user.
2. In the extracted setup root use PowerShell 7 with `sqlcmd` on PATH and integrated administrative authentication. Stop on any error.

   ```powershell
   $sqlServer = Read-Host 'Approved SQL Server hostname or instance'
   pwsh -NoProfile -File ./Database/Initialize-Subscriptions.ps1 -SqlServer $sqlServer
   if ($LASTEXITCODE -ne 0) { throw 'Do not enable subscriptions.' }
   ```

3. In `SsrsWeb` verify one application row at version 3 and one Hangfire row at version 9. Assign the worker database user to `SsrsSubscriptionRuntime` and a separate operator to `SsrsSubscriptionAdministrator`. Keep migration rights separate. Neither role needs `db_owner`.

   ```sql
   SELECT [Version] FROM [subscriptions].[SchemaVersion] WHERE [Id] = 1;
   SELECT [Version] FROM [HangFire].[Schema];
   ```

4. Merge `Subscriptions` from the [example](../../src/SsrsPortal/application.Example.json) into [protected configuration](README.md#external-configuration-provisioning). Leave it disabled. Set the [connection, public origin and Postmark values](#configuration-bounds-and-scheduling). Verify sender/domain, transactional stream, SQL access and outbound TLS to `https://api.postmarkapp.com/email`, Entra and SSRS.
5. Verify [IIS startup settings](#existing-iis-settings). Set `Subscriptions:Enabled=true`. Recycle a running compatible pool. For first deployment keep the site and pool stopped with automatic startup disabled through [validation](releases.md#validate-the-host).

### Check startup

After startup check protected logs and Event Viewer for schema and Hangfire failures. Verify the worker starts without interactive login and inspect [queue and delivery status](#execution-links-and-delivery-outcomes). Use [DEV acceptance](../live-acceptance.md#subscription-delivery) for controlled delivery tests.

## Upgrades and maintenance

1. If delivery must stop, pause or disable subscriptions. Drain and stop **every** worker sharing the queue, including overlapping processes. Back up the database, configuration and keys.
2. For enabled schema 1 or 2, run the [matching administrative setup](#deployed-host-subscription-provisioning) before deploying the schema-3 build. Preserve jobs, definitions, audit and history. Never restart incompatible workers. [Migration compatibility](../behavior/subscriptions.md#schema-and-worker-startup)
3. Avoid unnecessary scheduled recycles. After deployment [check startup](#check-startup) and latest missed work. Worker limits apply per instance.

## Execution, links and delivery outcomes

Match the execution ID, status, diagnostic and provider activity. With appropriate SQL access check queue age and workers in `HangFire`. Never edit job tables or reset send markers.

| Status | Action |
| --- | --- |
| Pending or Running | Check worker availability, scheduling, queue and [claim recovery](../behavior/subscriptions.md#occurrences-claims-and-recovery). Allow bounded retries for known pre-send transient errors or explicit HTTP 429. |
| Delivered | Postmark accepted the message. Use MessageID to check provider activity and bounces. Confirm inbox receipt separately. |
| Failed or Skipped | Inspect diagnostics, schedule, owner and tenant. Failed has no confirmed delivery or automatic attempts remaining. For `report-link-inputs` or oversized links, shorten inputs or use attachment-only delivery. |
| Unknown | **Never blindly resend.** The provider may have accepted the email. Compare provider activity with execution metadata before considering a deliberate new occurrence. [Send markers and retry limits](../behavior/subscriptions.md#provider-boundary) |

Links require normal Entra and catalog access and run fresh data. Hidden effective inputs require attachment-only delivery. Review [encoded byte limits](README.md#report-link-hosting) and [link checks](../behavior/subscriptions.md#links-and-attachments).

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

With separate SQL read authorization inspect `[HangFire].[Server]`, `[HangFire].[JobQueue]`, `[HangFire].[Job]` and `[HangFire].[State]` alongside application execution IDs. Do not edit Hangfire tables to resolve delivery ambiguity.

Back up definition, owner, audit and history tables with the database. History stores diagnostics, not output. Apply organizational retention through a reviewed future migration; this version does not destructively purge subscription/audit history.

<a name="rollback-and-dev-acceptance"></a>

## Rollback

Before rollback, set `Subscriptions:Enabled=false` in the protected external file. Drain and stop all instances using the previous settings. For an unresolved cutover, follow [explicit application-file recovery](troubleshooting.md#deployment-failure-and-explicit-recovery). For an already successful release use a new qualified version. Preserve the database and backups. There is no down migration. Disabled hosts do not process lingering Hangfire work.

The IIS toolkit restores managed application files only. It does not roll back the `SsrsWeb` or `HangFire` schemas/data, Postmark deliveries, external configuration or Data Protection keys. Back up subscription SQL state, configuration and keys through their separate infrastructure procedures.

Reenabling reuses durable state, catches up only the latest missed occurrence, and never automatically resends Unknown. Reenable only an application matching application schema 3 and Hangfire schema 9.

[Controlled rollback and delivery acceptance](../live-acceptance.md#subscription-delivery)

## Setup archive

Obtain Actions artifact `ssrs-web-administrative-setup-<run>-<attempt>` from the [release producer](../../.github/workflows/release.yml) for the reviewed commit. Extract the Actions download, then `administrative-setup.zip` into a protected directory. Before first deployment or after artifact expiry, [generate and test the archive](../verification.md#packaging-and-repository-checks) at the approved commit. Match `setup-manifest.json` to that SHA and verify the file hashes. Obtain separate execution authorization.

The administrative ZIP contains the database scripts, IIS helper, Hangfire licenses and attribution under `Database/Licenses/Hangfire` and project LICENSE and COPYRIGHT.md under `Database/Licenses/Project`. It preserves SQL bytes and includes no operational JSON or credentials. [Archive builder](../../scripts/release/New-SubscriptionSetupArtifact.ps1)

Use `-TrustServerCertificate` only for a deliberately trusted server. For manual installation instead of the PowerShell command, run `Database/001-Subscriptions.sql`, `Database/002-Hangfire.sql` and `Database/003-SubscriptionPermissions.sql` in order in SSMS against `SsrsWeb`. [Installer provenance](../../scripts/subscriptions/vendor/hangfire/README.md)

## Existing IIS settings

Verify the .NET 10 Hosting Bundle, `Web-AppInit` and [in-process hosting, pool lifecycle and locked ANCM policy](README.md#host-setup). Check canonical IIS `warmup.dll` registration and the effective site module without type or precondition. Fresh commissioning supplies these settings. For existing IIS changes during approved maintenance, run the helper in elevated PowerShell from the extracted setup root. Use names from `Deployment\host.json`. Verify the locked ANCM setting separately.

```powershell
$siteName = Read-Host 'Recorded IIS site'
$applicationPool = Read-Host 'Recorded IIS pool'
pwsh -NoProfile -File ./Operations/Configure-SubscriptionIis.ps1 -SiteName $siteName -ApplicationPool $applicationPool
if ($LASTEXITCODE -ne 0) { throw 'Inspect IIS before continuing.' }
```

## Local Development initialization

1. Complete [local DEV setup](../../README.md#run-locally-against-dev-ssrs). Use a dedicated empty local `SsrsWeb` database and the Windows identity that runs the portal. Have a migration administrator run [001-Subscriptions.sql](../../scripts/subscriptions/001-Subscriptions.sql) in that database. The application never installs the application schema.
2. Choose one Hangfire installation method.
   - **Manual** — run [002-Hangfire.sql](../../scripts/subscriptions/002-Hangfire.sql) and then [003-SubscriptionPermissions.sql](../../scripts/subscriptions/003-SubscriptionPermissions.sql) as administrator in the same database. Assign the local user's database principal to `SsrsSubscriptionRuntime`.
   - **Development bootstrap** — only for a missing Hangfire version table or row. A database owner can initialize an isolated local database. Otherwise arrange application runtime access and database `CREATE SCHEMA` and `CREATE TABLE`, plus permission to alter an existing `HangFire` schema owned by another principal. After installation, have the administrator run 003 and assign the runtime role before switching to a least-privilege user. Keep deployed workers separate from setup identities.
3. Fill in the protected [settings](#configuration-bounds-and-scheduling) with your local SQL connection, HTTPS portal origin, sender, stream and token. Enable and [start the portal](../../README.md#run-locally-against-dev-ssrs). Expect application version 3 and Hangfire version 9. Subsequent starts need no DDL. Other versioned schemas require administrator migration even in Development.

SQL connection errors identify the stage and retain `SqlException` as `InnerException` for Visual Studio inspection. Schema errors identify the object and expected/observed versions. SELECT/install permission errors explain required access and manual alternatives. Protected SQL logs are administrator information; messages omit connection strings and provider tokens. Failed checks or installation stop startup before workers or recurring registration start.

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
