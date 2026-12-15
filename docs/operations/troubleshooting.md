# Logging and troubleshooting

[Operations](README.md) · [Commissioning and deployment](../clc-deployment.md)

| Symptom | Start here |
| --- | --- |
| Admission blocked, runner offline, IIS or worker startup failed | [Startup checks](#startup-troubleshooting-and-deployment) · [Runner maintenance](#existing-runner-only) |
| Hosted job failed before deployment | [Release verification](#release-verification) |
| Failed deployment, failed readiness or pending cutover | [Choose retry, restore or repair](#deployment-failure-and-explicit-recovery) |
| Portal opens but reports fail | [SSRS diagnostics](#detailed-ssrs-diagnostics) · [Catalog visibility](README.md#visibility-changes-and-diagnosis) · [Report interaction recovery](../behavior/report-expand-collapse.md#same-execution-update-and-recovery) |
| SQL polling or delivery issue | [Monitor recovery](catalog-monitor.md#polling-invalidation-and-recovery) · [Delivery outcomes](subscriptions.md#execution-links-and-delivery-outcomes) |
| Missing or oversized logs | [File settings and fallback](#persistent-file-logging) · [Live checks](#live-iis-acceptance) |

Retain the affected target, timestamp, run and attempt, diagnostic code and browser Reference where available. Keep logs and incident extracts restricted. Never attach raw production faults, credentials, callbacks, query strings or report data to an issue.

## Startup troubleshooting and deployment

| Finding | Action |
| --- | --- |
| Hosted admission rejected | Select protected `master` and the intended target. Remove both commissioning variables from repository and organization scope, even empty definitions. [Environment settings](../clc-deployment.md#1-verify-github-configuration) |
| Shell or checkout fails | [Check Git and stable x64 pwsh](../clc-deployment.md#4-verify-the-runner-service) under the service identity and effective PATH. |
| Preview or adoption blocked | Open the summary and **Run the pinned host operation** log. Preserve partial scaffolds. For nonempty `Deployment` storage, establish whether the host is already managed before [considering adoption](../clc-deployment.md#existing-managed-hosts). |
| `Clc.RuntimeIdentity` | Compare `CLC_RUNTIME_ACCOUNT` in the target environment with the configured pool account. Check password and effective logon and deny rights locally. [Pool setup](../clc-deployment.md#configure-iis) |
| `Clc.HttpsBinding` | Check installed certificates, hostname, local address and competing IIS or HTTP.sys registrations. |
| `Clc.IisEnvironment` | Inspect the new pool in IIS Manager. Confirm initialization could set and read back `ASPNETCORE_ENVIRONMENT=Production`. Preserve any partial scaffold. |
| Environment selector warning | Check machine, pool default, pool and site ANCM selectors. Both targets require `Production`. A machine-level change may need an IIS service restart in maintenance. |
| `Clc.InsufficientAccess` | Check the deployment account's access to the reported path and operation. Check the actual pool account separately for [worker access](README.md#post-initialization-ntfs-permissions) and [profile and keys](README.md#persistent-data-protection-keys). |

For an application that will not start, work in this order.

1. Inspect IIS and Windows Application events and protected hosting output for Hosting Bundle or ANCM errors before managed startup.
2. Check sanitized hosting stderr for early configuration failures. Verify the [external path and ACL](README.md#external-configuration-provisioning) and the named section. Bootstrap errors never replay into files.
3. Check [Logs](#persistent-file-logging) for sanitized hosting and dependency failures. If file readiness fails, correct permissions, locks or disk space. Keep the DPAPI profile and retained key material intact.
4. Resolve any [pending deployment](#deployment-failure-and-explicit-recovery) before restarting. Otherwise repeat the failed check. Keep fresh resources stopped until managed deployment.

### Existing runner only

1. Match the GitHub entry to the local installation. Inspect its `.runner` file for the runner name and repository URL. Check Windows Services for a service pointing into that installation.
2. If the matching service is configured, [verify the service](../clc-deployment.md#4-verify-the-runner-service) and continue with that registration. Resolve any repository, hostname or installation mismatch with the infrastructure owner before proceeding.
3. If the matching registration lacks a complete service setup, wait for any job to finish and stop any interactive session for that runner. On the runner's GitHub details page, select **Remove**.
4. From the verified installation directory in an elevated console, run the Windows `config.cmd remove` command shown by GitHub with its removal token. It removes the repository registration, local runner configuration and any service managed by that installation. Keep the extracted runner, `_work` and unrelated files. [GitHub runner removal](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/remove-runners#removing-a-runner-from-a-repository)
5. Return to [registration step 2](../clc-deployment.md#3-register-or-verify-the-github-runner) for a fresh token. Choose Windows service operation during configuration, then verify the service. [GitHub Windows service setup](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/configure-the-application?platform=windows)

## Release verification

A failure before the Windows deployment job usually concerns the tagged source, producer job, package contract, shared source pin, release immutability or published digest. Check the hosted job summaries and the [release and toolkit reference](README.md#release-and-toolkit-reference). Keep published assets immutable. If a built release needs new bytes, qualify a new permitted tag.

Hosted package creation, publication and routing use the pinned toolkit's scratch selector. It verifies that `RUNNER_TEMP` is writable NTFS and falls back to the runner account's `LocalApplicationData` if needed, including when the temporary volume uses ReFS. If selection fails, check both locations for writable NTFS. [Pinned scratch selector](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/tools/HostedScratch.ps1)

Retry publication only with the original qualified producer artifact. For a failed deployment after successful publication, preserve the published digest. The deployment job can reuse the immutable Release after the Actions artifact expires. [Release orchestration](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/shared-release-orchestration.md)

## Deployment failure and explicit recovery

Stop further releases. Save the job log and `deployment-summary.json` if available. On the affected host, inspect native ProgramData `clc-ssrs-web\Deployment\state.json`, the relevant `attempt-<ID>` directories and IIS. Preserve the receipt, pending record, backups and failure evidence. Never clear a pending attempt by editing records, adopting again or copying files manually.

| Observed state | Next action |
| --- | --- |
| Download, verification, staging or external validation failed with no pending cutover | Correct the reported issue, including any named setting in `Config\application.json`. Both targets require `Portal:Diagnostics:ShowDetailsInBrowser=false`. Rerun only the failed deployment job against the same immutable release. |
| Shutdown or backup interrupted before replacement, `pending.backupSha256` null | Verify files intact and inspect prior IIS states. The toolkit attempts to restore IIS automatically. After correcting the cause a normal retry can reconcile interrupted shutdown. To restore only the recorded IIS state use the explicit restore below. |
| `RecoveryRequired` or pending backup digest present | Files may have changed. Preserve the verified backup, correct the cause and choose **one** of restore or authorized repair forward. A normal retry is blocked. |
| Final receipt write uncertain, conflicting evidence or unreadable state | Stop. The toolkit attempts to disable startup and stop IIS on an unconfirmed cutover. Confirm actual site, pool and worker state. Have the administrator resolve storage and reconcile the receipt and pending attempt before selecting a path. Never infer success from a running site. |
| Successful receipt with no pending attempt | Explicit restore requires an unresolved attempt. For a replacement release, use a new authorized higher version. Preserve the previous backup. |

For `TlsFailure` check the selected hostname, private key, chain and HTTP.sys listener. For `LocalConnectionFailure` check the binding and active local interfaces. For `IdentityMismatch` compare application ID, release ID, full source SHA and environment. For HTTP 500/503 inspect [startup logs](#startup-troubleshooting-and-deployment). Keep TLS verification enabled.

### Prepare for explicit recovery

1. Reserve an exclusive maintenance window. Verify no deployment, commissioning or other recovery is running or queued. Match the host and target to `host.json`. Check the unresolved `pending.attemptId` in `state.json` against the failure evidence. A repair job may have its own attempt ID. Use the **pending** one.
2. For file recovery confirm site and pool stopped, both startup flags disabled and zero workers. If hosting or shutdown is uncertain, have the IIS administrator stop both and confirm process exit before proceeding. Retain in-process hosting. Check the selected version works with current configuration, keys, SQL and dependencies. [Subscription rollback precautions](subscriptions.md#rollback-and-dev-acceptance)
3. On the affected server use a fresh elevated stable x64 PowerShell 7.6.6+ session within 7.x. Verify the [pinned toolkit](README.md#release-and-toolkit-reference) against the affected release and obtain the local manifest path from its [verified installation](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/installation.md). Enter the target ID and account used for Validate. Stop on any error.

```powershell
$ErrorActionPreference = 'Stop'
$manifest = Read-Host 'Absolute path to verified Clc.Deployment.psd1'
Import-Module $manifest
$targetId = Read-Host 'Recorded target ID (ssrs-web-dev or ssrs-web-production)'
if ($targetId -cnotin 'ssrs-web-dev','ssrs-web-production') { throw 'Check the target.' }
$hostInputs = @{
    ApplicationId = 'ssrs-web'
    TargetId = $targetId
    ExpectedRuntimeAccount = Read-Host 'Target environment CLC_RUNTIME_ACCOUNT'
    RuntimeEnvironment = 'Production'
}
$attempt = Read-Host 'Exact pending.attemptId from state.json'
Test-ClcDeploymentHost @hostInputs | Format-List *
```

Resolve unrelated findings before proceeding. A pending backup normally reports `RecoveryRequired`. A pending attempt without a backup digest can still report ready. Keep this session for the chosen command.

### Restore the prior state

Enter a nonsecret incident code such as `INC-123` (1–128 ASCII letters, digits, underscores, dots or hyphens, starting with a letter or digit).

```powershell
$reason = Read-Host 'Incident code'
Restore-ClcIisDeployment @hostInputs -AttemptId $attempt -Reason $reason
```

- `RestoredPrevious` means the verified prior files were restored and exact readiness passed. Check the prior receipt and IIS startup.
- `RestoredEmpty` or `RestoredFiles` means no prior successful receipt. Verify original application contents and leave IIS stopped.
- `RestoredIis` means replacement had not been authorized. Verify prior runtime states and startup flags.

Continue with [post-recovery checks](#confirm-recovery). Do not also run repair forward.

### Repair forward

Use `Invoke-ClcIisDeployment -RepairFromAttempt` only with explicit authorization and a pending backup digest. Use the same immutable package after correcting the cause or a newer qualified release for the same target and repository. Match the release to both current and pending ordering constraints. Obtain the archive, digest, exact tag and commit from the authorized publication. Verify the toolkit pin before use. Do not derive the expected digest from the local download.

```powershell
$packageInputs = @{
    ArchivePath = Read-Host 'Absolute local path to published release.zip'
    ExpectedSha256 = Read-Host 'Published SHA-256 (64 lowercase hex digits without prefix)'
    ReleaseTag = Read-Host 'Authorized tag'
    ExpectedSourceCommit = Read-Host 'Published full lowercase source SHA'
    ExpectedRepository = 'clcdpc/ssrs-web'
    ToolkitRevision = Read-Host 'Verified full lowercase toolkit commit SHA'
}
Invoke-ClcIisDeployment @hostInputs @packageInputs -RepairFromAttempt $attempt
```

Expect `Deployed` and a new receipt referencing the original backup.

### Confirm recovery

Recheck `state.json` for cleared pending state and the expected receipt. Repeat [Validate](../clc-deployment.md#7-validate-the-deployment-host). For a running release, verify one worker, startup flags, exact readiness and [live checks](../clc-deployment.md#9-verify-live-application-acceptance). Preserve the original attempt. On failure keep the host isolated, retain the new evidence and reassess the durable state. Application recovery leaves Config, Keys, Logs, SQL and delivery state to their separate procedures. [State transitions](../behavior/deployment.md#cutover-and-recovery-state) · [Toolkit recovery](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/deployment.md#retry-and-recovery)

## Detailed SSRS diagnostics

1. Start with the browser Reference. Search the protected ProgramData `clc-ssrs-web\Logs` files for it, `Portal failure` or the operation. Match Trace and SOAP references across shared requests. Default `SsrsPortal` Debug logging already includes bounded failures when `DetailedFailuresAtDebug=true` (the default). Treat them as sensitive.
2. If Debug is disabled and more detail is approved, edit the existing `Portal:Diagnostics` object in protected `Config\application.json`. Set `Enabled=true` to promote details to Warning. Leave `ShowDetailsInBrowser=false` on every deployed host. Preserve the other settings. Restart or recycle after editing.
3. For an authorized **local Development** test only, set `ShowDetailsInBrowser=true` and restart [the local process](../../README.md#run-locally-against-dev-ssrs). For Visual Studio's `https` profile register `https://localhost:7108/signin-oidc` instead of the command-line port. Use `UseMock=false` and `TestAuth=false` for real services.
4. Use the table below. After investigation restore `Enabled=false` and `ShowDetailsInBrowser=false` and restart or recycle. Check for a safe browser message and Reference. Default Debug capture can continue. Restrict, retain or remove sensitive logs under operational policy.

| Diagnostic evidence | Investigation |
| --- | --- |
| HTTP 401/403, `http-credentials` | Check the actual Windows process/app-pool AD identity and SSRS access. Entra sign-in does not supply outbound SSRS credentials. |
| SOAP `soap:Server`, detail `ErrorCode=rsAccessDenied` | Check SSRS permissions for the reported operation and root/ancestor/report. An HTTP 500 SOAP permission fault is different from an HTTP authentication rejection. |
| `redirect` or `content-type`, HTML excerpt | Confirm the configured HTTPS `/ReportServer` origin routes to `ReportService2010.asmx` or `ReportExecution2005.asmx`; investigate login/proxy/error pages. Redirects remain disabled. |
| `response-contract`, missing `Values` or unexpected wrapper/namespace | Compare the upstream response with the Microsoft WSDL. GetProperties requests use `Properties`; responses require `Values` for this application's visibility decision. No invalid legacy response fallback is accepted. |
| `xml`, `XmlException` and response excerpt | Investigate malformed/truncated SOAP, proxy content or incompatible services. DTDs remain prohibited. |
| `NameResolutionError`, `ConnectionError`, nested socket errors | Check DNS, host/port reachability and service availability from the actual worker identity/host. |
| `SecureConnectionError`, nested `AuthenticationException` | Check certificate name, chain, expiry and trusted roots under the worker. Correct trust/server configuration; never disable HTTPS validation. |
| `timeout`, cancellation cause and elapsed time | Compare the request/SOAP deadline with SSRS execution and data-source timeouts; check server load and reduce the requested data range. |

If sign-in succeeds but the catalog reports “The report service is unavailable,” inspect `GetProperties` in the protected logs or local Development details. Look for `Operation: GetProperties` and the management endpoint to distinguish these cases.

- HTTP 200 with `GetPropertiesResponse is missing required Values`.
- HTTP 500 with the actual `rsAccessDenied` fault and detail.

This distinguishes a contract mismatch from AD-account SSRS permissions. Later report failures identify their operation and underlying error in the same display/logs. These are expected diagnostics, not live-server test results.

### Diagnostic disclosure and limits

Browser details are independent of server logging. They require authentication, Staff tenant/`ReportViewer` authorization, and loopback addresses (IPv4 or IPv6) for both the original peer and effective remote IP. Remote clients through local proxies are ineligible; missing connection information also denies details. All non-Development environments, including Production and Staging, reject browser-details configuration at startup, even with server logging disabled. Server logging with browser details false is allowed outside Development.

Eligible page failures show encoded, preformatted diagnostics. API failures keep normal JSON fields and add `diagnostics` only for eligible requests; the parameter page displays it as text. Other HTML/JSON responses keep sanitized messages, existing status codes, security headers and the request Reference. No unauthenticated diagnostic endpoint or stored-error lookup exists.

Captures include SOAP 1.1 fault code, faultstring, detail XML and fault XML, including HTTP 500 faults. Invalid XML, content types or envelopes include a bounded body excerpt. Contract errors identify missing/invalid fields and operation/endpoint/HTTP context. Original exception objects, messages, inner exceptions and stacks remain intact. Presentation formats the chain without sending unbounded exception objects to logging providers. HTTP 401/403 keep the safe credentials category; ordinary upstream/contract failures keep 502 behavior. Timeouts retain 504 where previously applicable.

Report interaction privacy overrides detailed logging. ToggleItem, HTML render and synchronization diagnostics omit upstream bodies/faults and exception text. Export/resource failures also suppress content once an execution has toggle controls. Operation, HTTP status, timing and correlation references remain available. Never log runtime toggle IDs, execution IDs, action tokens or rendered report values, even with Debug or explicit diagnostics enabled.

Diagnostic character limits:

- Body/fault excerpts: 8,192 each; fault code: 1,024; fault message: 2,048. Error pages are read only to a bounded prefix when status/type establishes failure.
- Browser presentation: 32,768.
- Server failure blocks: 98,304; ordinary file exceptions: 65,536; whole entries: 131,072 plus the entry delimiter.
- Nested exceptions: up to 16, with explicit `[truncated]` markers. Normal messages/stacks are no longer capped at 8 KiB.

Structured values have depth, item and total traversal/character budgets. Parameter names/values remain available within those bounds. Full XML responses retain `MaxSoapBytes`, DTD prohibition and normal deadlines.

Logs omit complete outgoing SOAP requests, authentication secrets and successful report output. Filtering covers XML/encoded fields, credential assignments, Bearer/Basic/Negotiate/NTLM values, JWTs, known configured secrets, request cookies/authorization/antiforgery values, structured secret keys and scopes. It also covers raw exceptions sent to ILogger; originals remain intact in memory. Do not supplement diagnostics with request/body tracing.

**Protect detailed logs as sensitive operational data.** Upstream faults may contain catalog paths, account/server/database names, SQL text, data-source errors and echoed report values. Authentication filtering does not make faults safe to distribute broadly. Restrict log access, retention and support extracts. Never commit raw production faults or logs. TLS validation, Windows integrated authentication and Entra authorization are unchanged.

Ordinary failures have one detailed block at the SOAP producer or consuming boundary. Other boundaries emit correlation lines; default Debug details also retain a Warning summary. SOAP producers log failures even if every HTTP waiter disconnects. Shared catalog work may have another originating SOAP reference. Per-request trace/SOAP-reference lines link each browser Reference to its producer.

Context includes report selection/parameters, execution/page/export timing, cancellation, session replacement/expiry/cleanup and application lifecycle. SQL monitor failures retain safe server/database/query identifiers, filtered exception chains, categories, schema/timeout/permission classification and refresh/recovery decisions. Connection strings are never logged. Authentication logs include sign-in/rejection and tenant/role/session decisions with identity/reference context, but no raw callbacks or tokens.

## Persistent file logging

`Clc.Logging` 0.1.0-beta.2 supplies reusable NLog setup and Microsoft `ILogger<T>` integration, with `Clc.Configuration` 0.1.0-beta.5, NLog 6.2.2 and NLog.Extensions.Logging 6.3.0. ssrs-web owns the SafeLogLayout output sanitizer and registers one configured NLog path. No nlog.config is required. There is no appsettings fallback, logging environment override, arbitrary log path or hot reload.

DEV and Production write to `clc-ssrs-web\Logs` under their respective native Windows ProgramData known folders. Config and Logs are siblings outside website/release directories and survive deployment and recycling. Logging can create Logs if permitted. Administrators should provision it first so the service needs no write access to the ProgramData application root.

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

NLog rolls dates on the first event after midnight and rolls size without restarting. One bounded event or flushed batch may exceed the 50 MiB threshold before rollover. Age cleanup covers matching files, including same-day archives, at startup/rollover as events arrive. Bootstrap does not touch files or delete archives; configured retention applies only after loading the authoritative snapshot. No separate service cleans up while the app is idle/stopped. Restarts append to existing files, including the latest numbered same-day file after size rollover. Existing logs remain in place across deployment. Disk use depends on traffic; monitor free space and tune category levels.

### Startup probe and failure handling

The application wraps the package's file-to-stderr fallback route in a native NLog async queue: 256 events, blocking overflow, batch size 1 and 10 ms between batches. NLog precalculates SafeLogLayout on the producing thread while request secrets and scopes exist, for both destinations. Fatal startup and normal shutdown allow five seconds to flush. OS crashes, forced kills or IIS timeouts can still lose queued events.

Before external configuration finishes loading, bootstrap and startup failures go only to sanitized stderr. Those early records are never replayed into persistent files. After registration, enabled file logging must pass an application-owned readiness probe before host construction or serving requests: emit a unique nonsecret Info marker through the native configured pipeline, flush, then verify the marker in a bounded tail of the actual current-day file (including size suffixes). Microsoft category settings such as `None` cannot suppress this check; directory creation or stderr fallback cannot satisfy it. Failure intentionally stops startup with guidance to check Logs permissions, locks and disk space. Runtime file failures instead fall back through SafeLogLayout to native stderr and retry files on subsequent events; recovery resumes persistent output without routine duplication. The former custom fallback warning banner is no longer emitted. Retain hosting stderr if fallback records are required. IIS stdout is not the normal destination. The outer fatal handler avoids duplicating an already logged exception and exposes only a sanitized exception to hosting. [Logging implementation](../../src/SsrsPortal/Logging/ApplicationLogging.cs) · [File tests](../../tests/SsrsPortal.Tests/FileLoggingTests.cs)

Use one IIS worker and **disable overlapped recycling** (`recycling.disallowOverlappingRotation=true`). The old worker must drain and close files before its replacement writes. Allow shutdown time for request/background-service draining and log flush. Recycling invalidates in-memory report sessions. Web gardens, overlapping workers and farms require coordinated file targeting/retention and distributed sessions before use. NLog's core file target supports one writer here.

## Live IIS acceptance

Complete these checks under an authorized DEV host procedure; synthetic file tests do not prove live ACL or IIS behavior.

1. Verify effective Config read/traverse and Logs create/append/rotate access under the actual regular AD pool identity. Confirm it cannot modify Config or the ProgramData application root and is not a local administrator.
2. Confirm one worker and non-overlapping recycle. Verify early bootstrap entries in hosting stderr, then configured readiness/startup entries in the ProgramData Logs sibling, outside the website and release directories. Early entries must not be replayed into files.
3. Correlate a browser Reference with Trace/SOAP-reference log fields. Confirm useful bounded failure details while credentials, cookies, authorization headers, tokens, raw callbacks, outgoing SOAP requests, and successful report output remain absent.
4. On an isolated DEV log directory, exercise permitted size rollover, local-date rollover after midnight, and age retention. Confirm recent same-day archives remain, restore normal limits, and do not modify operational evidence timestamps.
5. Recycle and replace a release. Confirm normal shutdown flush/append, handles close, logs persist, and report sessions are discarded as documented.
6. In a controlled outage, verify unavailable Logs fails startup with safe process/hosting output and runtime write failures use filtered fallback output then recover after access/free space returns. Keep routine IIS stdout and request/body tracing disabled.
