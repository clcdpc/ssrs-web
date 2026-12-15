# Windows Server 2022 / IIS operations

Use authorized administrators for host, directory, Entra and live SSRS changes.

| Task | Start here |
| --- | --- |
| Install or release | [Commission or adopt](../clc-deployment.md) · [Validate](releases.md#validate-the-host) · [Deploy](releases.md) · [Verify](releases.md#verify-the-release) · [Recover](troubleshooting.md#deployment-failure-and-explicit-recovery) |
| Maintain configuration | [Change or rotate settings](#protecting-and-changing-configuration) · [Portal defaults and limits](#configuration-reference) · [Logging](#persistent-file-logging) · [Link limits](#report-link-hosting) |
| Check the host | [IIS policy](#host-setup) · [Binding JSON](#https-binding-input) · [NTFS grants](#post-initialization-ntfs-permissions) · [Key ring](#persistent-data-protection-keys) |
| Manage staff access | [Onboard a tenant](#registration-and-assignment) · [Catalog policy](#shared-catalog-policy) · [Revoke access](#cookies-and-revocation) |
| Operate optional services | [SQL catalog monitor](catalog-monitor.md) · [Subscriptions and Postmark](subscriptions.md) |
| Investigate | [Symptoms and actions](troubleshooting.md) · [Catalog visibility](#visibility-changes-and-diagnosis) · [Release contracts](#release-and-toolkit-reference) · [Live acceptance](../live-acceptance.md) |

## External configuration provisioning

Use `clc-ssrs-web\Config\application.json` under native Windows ProgramData. For a new host follow [first configuration](../clc-deployment.md#provision-external-application-configuration). Preserve existing files. A trusted deployable binary can print the directory with `dotnet SsrsPortal.dll --clc-appdata-directory` without creating it or starting the host.

### Protecting and changing configuration

1. Schedule maintenance. Back up the protected file, keys and affected databases. Warn staff that recycle clears report sessions. Before removing a tenant [drain subscription workers](subscriptions.md#revocation-and-inspection).
2. Compare with the intended revision's [example](../../src/SsrsPortal/application.Example.json). Preserve approved values. Remove `Logging:File:Rotation` (even `Daily`) and `Subscriptions:MaxLinkCharacters` (even null or disabled). Review [logging](#persistent-file-logging) and [link limits](#report-link-hosting). Remove obsolete `Portal:ApprovedReports`, `Entra:TenantId` and `Entra:GroupId` from every old provider, including empty values.
3. Edit the protected file as administrator. Keep browser details off on both servers. Never pass secrets through environment variables or command lines. Check [effective ACLs](#post-initialization-ntfs-permissions) after saving. Keep Config and backups outside the website, release tree and checkout.
4. For a running compatible build recycle the dedicated pool or restart locally. For first deployment leave IIS stopped. When changing versions coordinate incompatible settings with cutover. [Validate the host](releases.md#validate-the-host) before deployment.
5. After startup check [logs](troubleshooting.md#persistent-file-logging), HTTPS readiness, sign-in and affected features. On failure [diagnose startup](troubleshooting.md#startup-troubleshooting-and-deployment) and restore compatible protected settings through approved maintenance before resuming.

### File format and startup

`Clc.Configuration` discovers the location and loads the startup snapshot. Hosting flags such as environment selection and `--urls` remain available. Operational settings come from the external file. The temporary `SsrsPortal:TestConfigurationFile` override is for isolated Synthetic Development fixtures. Both deployed targets and local Synthetic development use the same directory name. Local Synthetic startup can create a missing starter and stop. Operational changes require restart (`reloadOnChange:false`).

Use a JSON object (up to 4 MiB, maximum depth 32). Start from the reviewed [example](../../src/SsrsPortal/application.Example.json). Require `Portal`, `Entra` and a nonblank `AllowedHosts` string. Replace all `REPLACE_ME` markers, even in disabled operational sections. [Loader](../../src/SsrsPortal/Configuration/ExternalConfigurationLoader.cs) · [Validation](../../src/SsrsPortal/Configuration/ApplicationConfiguration.cs)

Missing, unreadable or invalid files stop Production startup before Entra/SSRS access. Diagnostics identify the file/section and remedy without exposing JSON values, credentials or parser/binder inner exceptions. Fix configuration and ACLs through [safe server diagnostics](troubleshooting.md#startup-troubleshooting-and-deployment). No appsettings or synthetic-authentication fallback is enabled.

## Host setup

[Prepare Windows and the runner](../clc-deployment.md#2-prepare-the-windows-server) · [Set credentials and logon rights locally](../clc-deployment.md#configure-iis) · [Microsoft IIS hosting](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/?view=aspnetcore-10.0)

Compare the effective configuration with this table. Fresh initialization sets pool and site policy. Administrators maintain existing resources.

| Inspect | Expected setting |
| --- | --- |
| Runtime | In-process, x64 Integrated, No Managed Code. One worker and `recycling.disallowOverlappingRotation=true`. Keep the generated release `web.config`. |
| Environment | `Production` on both targets. Fresh pools set only `ASPNETCORE_ENVIRONMENT`. Prefer it at pool scope or machine scope for a server default. [Existing selectors and warnings](../behavior/deployment.md#validation-and-readiness) |
| Account | Dedicated nonadministrator AD worker. `LoadUserProfile=true` and `setProfileEnvironment=true`. Preserve profile and keys. |
| Lifecycle | Application Initialization after restart, preload, AlwaysRunning, idle timeout zero, 90-second pool shutdown and locked 60-second ANCM shutdown. Both automatic startup flags off until first successful activation. |
| Authentication | IIS Anonymous Authentication for application OIDC. Allow outbound HTTPS to Entra discovery/token endpoints and SSRS. Enable SQL and Postmark access only as applicable. |
| Privacy | Disable detailed errors, routine stdout logging, request/body tracing, framework request-start and IIS `cs-uri-query` logging. Suppress proxy query logs too. Protect callbacks and report inputs. |

Production enables HSTS and HTTPS redirection. In-process IIS handles trusted forwarding. Additional forwarding uses framework loopback allowlists for one hop. Review trust explicitly for additional proxies without clearing allowlists. Test redirects and callbacks in the final topology.

### ANCM shutdown policy

Fresh commissioning sets the site-specific parent policy in protected `applicationHost.config`, outside replaceable content. For manual maintenance on an existing host, use the **actual selected site** in this policy.

```xml
<location path="REPLACE_WITH_ACTUAL_SITE" overrideMode="Allow">
  <system.webServer>
    <aspNetCore shutdownTimeLimit="60" lockAttributes="shutdownTimeLimit" />
  </system.webServer>
</location>
```

Preserve the prior site before cutover. Check the effective lock. Use inline ANCM configuration. For shared-configuration redirection, `enabled` must be absent or exactly false (case-insensitive). [Shutdown budgets and publish behavior](../behavior/deployment.md#from-tag-to-receipt)

Tune portal/SSRS deadlines and capacity only after synthetic load and approved live performance tests. Portal cancellation stops local requests/state, not remote SSRS server jobs. Pool recycling clears report executions. Local readiness does not establish remote service or live application acceptance.

### HTTPS binding input

Set `CLC_HTTPS_BINDINGS` to a JSON array (maximum 8,192 characters) of up to 16 binding objects for the selected target environment. Each object needs an explicit `hostname` and the 40-hex-character `certificateThumbprint` of an existing LocalMachine certificate with a private key and trusted server-authentication chain. Match each hostname to the certificate. Optional fields are `address` (a canonical local IPv4 or IPv6 address, or `*`), `port` (1–65535), `sni` (Boolean) and `certificateStore` (1–64 alphanumeric characters). Defaults are `*`, `443`, `true` and `My`, respectively. Use SNI when names share a listener.

```json
[
  {
    "hostname": "reports.example.org",
    "address": "*",
    "port": 443,
    "sni": true,
    "certificateStore": "My",
    "certificateThumbprint": "0123456789ABCDEF0123456789ABCDEF01234567"
  },
  {
    "hostname": "reports-alias.example.org",
    "address": "192.0.2.10",
    "port": 8443,
    "sni": false,
    "certificateStore": "My",
    "certificateThumbprint": "89ABCDEF0123456789ABCDEF0123456789ABCDEF"
  }
]
```

Replace the illustrative values with the target's approved local values. An omitted `https-bindings` input uses `CLC_HTTPS_BINDINGS`. A supplied array replaces the whole setting. Supply `[]` to defer bindings even when the variable is set. If both inputs are absent, use [manual IIS binding](../clc-deployment.md#configure-iis). Keep the same binding selection for Preview and Initialize. [Upstream binding contract](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#host-initialization)

### Post-initialization NTFS permissions

Fresh commissioning grants these defaults to the expected IIS worker SID, including when IIS credential configuration is deferred. Administrators own the initialized namespace. Administrators and SYSTEM receive inheritable Full Control.

| Directory | Commissioned runtime grant |
| --- | --- |
| `clc-ssrs-web` root | Traverse on this folder only |
| Application | Read and Execute on this folder, subfolders and files |
| Config | Read and Execute on this folder, subfolders and files |
| Keys | Modify on this folder, subfolders and files |
| Logs | Modify on this folder, subfolders and files |
| Inbox | No default worker grant |
| Deployment | No default worker grant |

Check effective access as the worker, including group membership and inherited Users, Authenticated Users and IIS_IUSRS grants. Remove broad access as appropriate. Keep Config read-only for the worker. Protect the toolkit, IIS configuration, backups, artifacts, files and records from untrusted changes. Adoption and matching Initialize preserve ownership and ACLs. [Validate does not verify worker grants](../behavior/deployment.md#validation-and-readiness).

### Persistent Data Protection keys

Infrastructure provisions `Keys` under the native ProgramData application root. For DEVWEB the default is `C:\ProgramData\clc-ssrs-web\Keys`. An optional `DataProtection:KeyRingPath` selects an existing absolute local directory outside replaceable application content. Keep the existing files, IIS runtime profile and Data Protection application name `clc-ssrs-web` across upgrades. Grant the actual worker read/write for key creation and rotation. Keep ownership and ACL administration with infrastructure. [Post-initialization permissions](#post-initialization-ntfs-permissions)

Use fixed local storage with no reparse points for configuration and key paths. The key directory accepts up to 1,024 XML files, at most 1 MiB each and 16 MiB total. Keep backups elsewhere. If inspection fails, preserve the ring and check metadata, ownership, permissions and profile before any change. [Key validation](../../src/SsrsPortal/Configuration/PersistentKeys.cs) · [Path checks](../../src/SsrsPortal/Configuration/LocalFileSystemPolicy.cs)

The Windows worker uses user-scope DPAPI under its own account and loaded profile. Startup inspects retained key metadata, verifies that usable keys decrypt, and completes a local protect/unprotect check before reporting readiness. The staged validator cannot test user-scope DPAPI. Changing the key directory, runtime account or user profile can invalidate existing authentication cookies and protected values.

## Multi-tenant Entra onboarding and global catalog policy

### Registration and assignment

1. In the home tenant, register one app for **Accounts in any organizational directory** (`AzureADMultipleOrgs`). Register each Web redirect URI `https://<portal>/signin-oidc` with any nondefault port and a protected confidential-client secret. All libraries share the `ClientId`. Personal accounts are unsupported. The authority is fixed at `/organizations/v2.0`; tenants also need explicit allowlisting. See Microsoft's [multi-tenant guidance](https://learn.microsoft.com/en-us/entra/identity-platform/howto-convert-app-to-be-multi-tenant).
2. Define an enabled role with exact value **ReportViewer**, a suitable display name and member type **Users/Groups** (`User` in the manifest). Its UUID belongs to the registration. The portal checks the role value in the ID token's `roles` claim; `Default Access` and group claims do not qualify. See [app roles](https://learn.microsoft.com/en-us/entra/identity-platform/howto-add-app-roles-in-apps).
3. Each member tenant's administrator creates the Enterprise Application/service principal for that registration and grants required consent. Set **Assignment required?** to **Yes**. Consent or service-principal creation alone grants neither staff access nor tenant admission.
4. Under Enterprise Application → Users and groups, assign staff or eligible security groups to **ReportViewer**. Synced AD security groups may use their Entra representation where supported; AD-only groups cannot. Group assignment needs applicable licensing, and nested memberships do not cascade. The portal does not resolve membership through AD, LDAP or Graph. See [assignment constraints](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/assign-user-or-group-access-portal).
5. Set distinct approved organizational GUIDs in nonempty `Entra:AllowedTenantIds`. Set `Entra:ClientId` and `Entra:ClientSecret` in the restricted external file. The portal denies malformed/empty tenant or object GUIDs, personal issuers, wrong audience/signature and missing exact role. Issuers must exactly match `https://login.microsoftonline.com/{tid}/v2.0`; signing-key validation binds the key issuer to that tenant/issuer. Group-overage users qualify only with the role.

### Shared catalog policy

Grant the IIS AD account only the SSRS read-properties, view and execute access needed for roots, ancestors, reports, linked targets, data sources and subreports. SOAP uses process credentials (`UseDefaultCredentials`) over trusted HTTPS.

Set canonical `Portal:AllowedRoots`, the global `Portal:ExcludedPrefixes` blocklist and explicit `Portal:ReportAccessPolicy=GlobalBlocklist`.

- A report path blocks that report. A folder blocks descendants using case-insensitive segment boundaries.
- An empty blocklist permits all visible Report and LinkedReport items within roots. Name-substring exclusions no longer exist. Explicitly list restored, archived, internal or system folders that must remain excluded.
- Use the [example](../../src/SsrsPortal/application.Example.json) and [configuration protections](#protecting-and-changing-configuration). Do not maintain an alternative allowlist. The external file is authoritative; there are no inherited operational array indices to clear. Recycle after edits.

The blocklist checks requested items, not dependencies. Native hidden reports and ancestor folders stay excluded. Unblocked reports may still use blocked, hidden or out-of-root targets, subreports and data sources through SSRS. Block linked aliases separately when needed.

SSRS controls definitions, credentials and execution, including custom code, shared datasets, external images and non-SQL sources. Unsupported credential prompts or parameter interactions remain visible but may fail safely.

All authorized staff share this catalog and may attempt unblocked reports available to the AD service account. `User!UserID` and other SSRS identity expressions use that shared identity, not Entra impersonation. Review its permissions and trusted report authors. No Entra tokens go to SSRS, and no tenant/report mapping or authorization database is added. OIDC/role/tenant checks, direct policy, owner-bound sessions, CSRF, cancellation and bounded output sanitization still apply.

### Cookies and revocation

Role/tenant checks run at sign-in, every cookie validation and endpoint authorization. Invalid protected tickets are rejected/deleted and their owner's executions cancelled. Cookies expire after 30 minutes without sliding renewal.

Roles are a sign-in snapshot. Directory changes take effect at a new Entra sign-in; existing cookies may last until expiry. There is no live directory lookup or continuous role-revocation service. Recycle clears executions, but retained keys preserve cookies. Processes started with a tenant removed from the allowlist reject its existing cookies. App sign-out deletes that browser's cookie and cancels its owner's executions.

For tenant removal on hosts that run subscriptions, stop or drain workers using the previous allowlist, including overlapping IIS workers. [Subscription revocation procedure](subscriptions.md#revocation-and-inspection)

<a name="live-entra-acceptance"></a>

[Live Entra acceptance](../live-acceptance.md#live-entra-acceptance)

## Configuration reference

Use the [portal options](../../src/SsrsPortal/Core/PortalOptions.cs) and [Entra validator](../../src/SsrsPortal/Security/StaffAuthorization.cs) when reviewing changes. Required values have no operational default. Sizes below are bytes, with MiB equivalents. See [report link hosting](#report-link-hosting) for IIS commissioning, [persistent keys](#persistent-data-protection-keys) for `DataProtection`, and [subscriptions](subscriptions.md#configuration-bounds-and-scheduling) for delivery settings.

| JSON setting | Required value, default and supported bounds |
| --- | --- |
| Hosting environment (`ASPNETCORE_ENVIRONMENT` preferred) | Set `Production` through hosting configuration for deployment. |
| `DataProtection:KeyRingPath` | Optional absolute local key directory outside application content. On deployed hosts defaults to `Keys` under the native application ProgramData root. [Persistent keys](#persistent-data-protection-keys) |
| `AllowedHosts` | Required approved portal hostnames separated by semicolons. Replace `REPLACE_ME` |
| `Portal:UseMock`, `Portal:TestAuth` | Both `false`; synthetic SOAP/authentication are Development-only, and test authentication requires mock SOAP |
| `Portal:Diagnostics:Enabled` | `false`. Set true to promote detailed failures to Warning when Debug is off. Faults may contain sensitive data. |
| `Portal:Diagnostics:DetailedFailuresAtDebug` | `true`; captures bounded server failure details at Debug, independent of browser details |
| `Portal:Diagnostics:ShowDetailsInBrowser` | `false`; Development only, and requires an authorized signed-in user plus loopback peer and effective address; rejected outside Development |
| `Portal:ReportServer` | Required HTTPS `/ReportServer` URL; no user info, query, fragment or alternate path |
| `Portal:AllowedRoots` | Required list of canonical catalog roots |
| `Portal:ReportAccessPolicy` | Required explicit value `GlobalBlocklist` |
| `Portal:ExcludedPrefixes` | `[]`; blocked canonical paths. An empty list permits visible reports and linked reports under the configured roots |
| `Entra:AllowedTenantIds` | Required nonempty, distinct organizational tenant GUIDs; the consumer tenant is rejected |
| `Entra:ClientId` | Required GUID for the organizational multi-tenant confidential application |
| `Entra:ClientSecret` | Required outside synthetic Development authentication; protected server-side secret in the external file |
| `Portal:RequestSeconds` | `30`; 1–120 seconds for the request deadline; SOAP operations also use this default timeout |
| `Portal:MaxSoapBytes` | `25,165,824` (24 MiB); 1,024–67,108,864 (64 MiB) for SOAP request/response XML |
| `Portal:MaxOutputBytes` | `16,777,216` (16 MiB); 128–33,554,432 (32 MiB) for decoded report output |
| `Portal:MaxConcurrentSoap` | Defaults to 8, range 1–32. Caps concurrent SOAP calls and API execution. Existing-session requests wait at their session gate first (up to `MaxStreams` waiters per session), then at most this many gate holders can queue for API execution. Other API work returns 429 when full. Session cancellation bypasses admission. |
| `Portal:MaxMetadataItems` | `6,000`; 1–10,000 combined catalog items |
| `Portal:MaxOptions` | `5,000`; 1–10,000 choices per parameter; selected values are also capped at 5,000 |
| `Portal:MaxParameters` | `100`; 1–200 parameters per report |
| `Portal:MaxReportLinkQueryBytes` | Defaults to 2,048 bytes. Range is 1 through `MaxReportLinkUrlBytes`. |
| `Portal:MaxReportLinkUrlBytes` | Defaults to 4,096 bytes. Maximum is 229,376 bytes (224 KiB). |
| `Portal:MaxStreams` | `100`; 1–200 output streams per rendered page |
| `Portal:MaxToggleActions` | `1,000`; 1–2,000 expand/collapse actions per rendered page; mappings also consume session budgets |
| `Portal:MaxSessions` | `100`; 1–500 logical sessions per process; a pending replacement may share its source session's capacity slot |
| `Portal:MaxSessionsPerUser` | `3`; 1–10 logical sessions per user; replacements reserve capacity before SSRS `LoadReport` |
| `Portal:SessionMinutes` | Defaults to 15 idle minutes, configurable from 1 to 60. Requests and a 30-second reaper check expiry. A replacement keeps its original available for rollback while it is active or within its own idle window. |
| `Portal:CatalogSeconds` | `600`; 1–3,600 seconds for catalog cache lifetime before refresh when needed |
| `Portal:MaxSessionBytes` | Defaults to 32 MiB. Range 65,536–67,108,864 bytes (64 KiB–64 MiB). Counts retained HTML, parameter names and values, stream and toggle mappings at their UTF-16 size, plus fixed overhead. |
| `Portal:MaxAggregateSessionBytes` | Defaults to 128 MiB, maximum 512 MiB. The minimum is `MaxSessionBytes + MaxSoapBytes + 2 × MaxOutputBytes` (88 MiB with defaults). Simultaneous operations and pending replacements share the aggregate budget. |
| `CatalogMonitor:*` | Disabled by default. See [monitor settings and TLS](catalog-monitor.md#settings). |
| `Subscriptions:*` | Disabled by default. See [delivery settings](subscriptions.md#configuration-bounds-and-scheduling). |
| `Logging:*` | Use the single [logging configuration reference](#persistent-file-logging), including levels, rotation, retention, bounds and removal of legacy `Rotation` |

Byte budgets cover accounted session content and buffers, not the CLR working set. XML/HTML parsers and framework objects add overhead. Monitor memory and size for concurrency. Active session leases reserve SOAP/output scratch space. Multiple workers or a farm require a reviewed distributed-session design.

## Persistent file logging

DEV and Production use `clc-ssrs-web\Logs` under native ProgramData, outside the release tree. Provision it first so the worker never needs root write access. Logging can create it if permitted. [Missing logs](troubleshooting.md#persistent-file-logging) · [Rotation, startup probe, filtering and diagnostic limits](../behavior/logging.md)

Files use local dates: `ssrs-web-2026-11-01.log`. Extra files use numbered suffixes, such as `ssrs-web-2026-11-01.001.log`. Entries start with a millisecond timestamp, UTC offset, severity and category. Message, template, JSON properties/scopes and any exception details follow; `---` separates entries. Events use this single text format without routine duplicate files. UTC offsets distinguish repeated daylight-saving hours.

The [external example](../../src/SsrsPortal/application.Example.json) uses these defaults.

```json
{
  "Logging": {
    "File": { "Enabled": true, "MaxFileSizeBytes": 52428800, "RetentionDays": 30 },
    "LogLevel": {
      "Default": "Information", "SsrsPortal": "Debug", "Microsoft": "Warning",
      "Microsoft.AspNetCore": "Warning", "Microsoft.AspNetCore.Authentication": "Warning",
      "System.Net.Http.HttpClient": "Warning"
    }
  }
}
```

Named levels Trace through None are accepted. Numeric or unknown levels fail safely. Daily rotation is automatic. **When reusing an existing `application.json`, remove the rejected legacy `Logging:File:Rotation` key**, including `"Rotation": "Daily"`. Size bounds are 1 KiB–1 GiB and retention is 1–3650 days, even with file output disabled. Optional `MaxArchiveFiles` accepts 1–10000. Omitting it preserves ssrs-web's historical unlimited archive count with age-based retention, overriding the shared package's count default. Unsupported options (including paths), empty/null option objects and malformed values stop startup without echoing values. Restart or recycle a running deployment after changes. `Enabled=false` sends configured events through SafeLogLayout to native stderr and skips persistent-file readiness without creating a log file.

## Report link hosting

Canonical `/report/...` routes identify catalog-authorized reports, not SSRS URL-access endpoints. Queries can contain report inputs. Apply [IIS and proxy privacy settings](#host-setup). Application exception and scoped execution logs retain their restricted access rules.

Clipboard and subscription links have two inclusive portal limits. `Portal:MaxReportLinkQueryBytes` defaults to **2,048 bytes** after the `?`. `Portal:MaxReportLinkUrlBytes` defaults to **4,096 bytes** for the escaped path (including any application path base) plus the `?` and encoded query when present. The origin and fragment are excluded. The defaults use the published IIS values for `maxQueryString` and `maxUrl`. Counting the path and query together is a conservative portal rule. IIS and proxies apply their own request filtering when the link is opened. [IIS request limits](https://learn.microsoft.com/en-us/iis/configuration/system.webserver/security/requestfiltering/requestlimits/)

Remove `Subscriptions:MaxLinkCharacters` from the external file even when its value is `null` or subscriptions are disabled. The deployment validator reports `Subscriptions.MaxLinkCharacters.Remove`. Review any custom limit against the query and URL byte counts.

Inspect the effective configuration at the SSRS Web site or application from an administrative PowerShell prompt. Substitute the initialized site name if it differs.

```powershell
$appcmd = Join-Path $env:windir 'System32/inetsrv/appcmd.exe'
& $appcmd list config 'ssrs-web/' /section:system.webServer/security/requestFiltering /config:*
```

If larger links are required, record the existing settings. This example sets an 8 KiB query and a 12 KiB URL limit for this site. Repeat the inspection and check the effective limits on any proxy in front of the site.

```powershell
& $appcmd set config 'ssrs-web/' /section:system.webServer/security/requestFiltering /requestLimits.maxQueryString:8192 /requestLimits.maxUrl:12288 /commit:apphost
```

For this example, use at most 8,192 query bytes and 12,288 combined bytes in the portal. Use lower values where a proxy requires them. Validate the external configuration and restart the portal through the commissioned procedure. Subscriptions recheck resolved defaults before delivery. Interactive runs and attachment-only subscriptions retain their own bounds.

[Test link boundaries through the deployed HTTPS endpoint](../live-acceptance.md#report-link-boundaries).

Independent application safeguards include the following limits.

- Kestrel request lines, total headers and HTTP/2 header fields: 256 KiB, matching the body bound.
- Link initialization and parameter-selection requests: 224 KiB.
- Inputs: 100 by default, at most 200.
- Selected values per input: at most 5,000, also bounded by `MaxOptions`.
- Each value: 2,048 characters. Catalog paths: 512 characters.

IIS and proxies can also reject particular encoded characters before ASP.NET Core runs. Include percent, plus, question-mark and Unicode report names in live verification. Preserve filtering, catalog authorization and the generated `web.config` security restrictions.

Recycling clears local catalog IDs and sessions, but canonical links remain valid. Existing-tab recovery can report expiry and restore the original link without rerunning. Fresh parameterized links follow [the workspace execution rules](../behavior/report-workspace.md#workspace-links-printing-and-recovery). Legacy opaque-ID addresses may fail after recycle. PDF Print and downloads use owner-bound sessions and no-store responses.

Complete [workspace live acceptance](../behavior/report-workspace.md#acceptance-status) on DEV/IIS. Optional [subscriptions](subscriptions.md) have separate delivery requirements; ordinary report execution does not depend on their database or provider.

## Release and toolkit reference

The consumer and application package use contract 4. The toolkit distribution uses format 4. The locked `Clc.Deployment.AspNetCore` `0.1.0-beta.20` companion uses validator and readiness contract 2. Shared workflows, commissioning and compatibility checks pin toolkit commit `35c62247da6891725c725f77006d361710212182`. [Consumer configuration](../../.clc/release.json) · [Toolkit release](https://github.com/clcdpc/clc-deployment/releases/tag/v0.1.0-beta.20) · [NuGet companion](https://www.nuget.org/packages/Clc.Deployment.AspNetCore/0.1.0-beta.20)

[Commission or adopt](../clc-deployment.md) · [Validate](releases.md#validate-the-host) · [Deploy a tag](releases.md) · [Producer identity, release lock digest, readiness and receipt format](../behavior/deployment.md) · [Restore or repair](troubleshooting.md#deployment-failure-and-explicit-recovery)

Back up Config, Keys, Logs and SQL independently. Monitor free space for staging and retained backups. Review completed attempt directories only in exclusive maintenance with runner jobs and manual operations stopped. Preserve current records, unresolved attempts, required backups and incident evidence under host retention policy.

<a name="discovery-and-refresh"></a>
<a name="navigation-and-execution"></a>

## Catalog cache operations

`Portal:CatalogSeconds` is the sole request-driven catalog lifetime. Change it in the external file and recycle after edits. [Discovery and refresh](../behavior/report-workspace.md#discovery-and-refresh) · [Navigation and execution](../behavior/report-workspace.md#catalog-and-navigation) · [SQL invalidation](catalog-monitor.md#polling-invalidation-and-recovery)

### Visibility changes and diagnosis

Warm browsing makes no SOAP calls. Normal execution does not force enumeration. Without a working monitor, visibility/removal changes may remain cached for up to `CatalogSeconds` on later requests. SSRS can still reject unavailable reports. Tune TTL or enable the monitor after verification for faster reconciliation.

Direct exclusions/policy changes do not rely on cached approval. Sessions retain their execution, cancellation and idle expiry while policy is unchanged. Any roots/blocklist change revokes all older sessions without inspecting dependencies. Operational edits require recycle.

Inspect operation, timing and byte-count logs. Cold/expired catalogs should show only root/ancestor GetProperties and recursive ListChildren. The synthetic 4,000-item fixture exposes 2,275 reports: two discovery calls for one root, five for sibling roots sharing an ancestor. Unchanged SQL polls add no SOAP traffic; relevant changes/recovery trigger one coalesced refresh.

Use `catalog`, `timeout`, `credentials`, `limit` and trace codes. [File logs](troubleshooting.md#detailed-ssrs-diagnostics) retain bounded parameters and filtered failures, but omit complete request bodies, SQL snapshot values, connection strings and successful output.

For an empty library, check canonical roots/exclusions, native Hidden metadata and AD catalog permissions. For visible reports that fail, inspect SSRS definitions, credentials and execution through approved administration. The portal neither prompts for data-source credentials nor approves source extensions/credential types or parses RDL. HTML/CSS/resource sanitization, iframe isolation and CSP remain mandatory after successful SSRS execution.

<a name="live-gate-checklist"></a>

[Live gate checklist](../live-acceptance.md#live-gate-checklist) · [Contributor verification](../verification.md)
