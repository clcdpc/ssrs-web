<a name="logging-and-troubleshooting"></a>

# Troubleshooting and recovery

[Operations](README.md) · [Commissioning](../clc-deployment.md) · [Deployment](releases.md)

| Symptom | Start here |
| --- | --- |
| Admission blocked, runner offline, IIS or worker startup failed | [Startup checks](#startup-troubleshooting-and-deployment) · [Runner maintenance](#existing-runner-only) |
| Hosted job failed before deployment | [Release verification](#release-verification) |
| Failed deployment, failed readiness or pending cutover | [Choose retry, restore or repair](#deployment-failure-and-explicit-recovery) |
| Portal opens but reports fail | [SSRS diagnostics](#detailed-ssrs-diagnostics) · [Catalog visibility](README.md#visibility-changes-and-diagnosis) · [Report interaction recovery](../behavior/report-expand-collapse.md#same-execution-update-and-recovery) |
| SQL polling or delivery issue | [Monitor recovery](catalog-monitor.md#polling-invalidation-and-recovery) · [Delivery outcomes](subscriptions.md#execution-links-and-delivery-outcomes) |
| Missing or oversized logs | [File settings and fallback](#persistent-file-logging) · [Log settings](README.md#persistent-file-logging) |

Retain the affected target, timestamp, run and attempt, diagnostic code and browser Reference where available. Keep logs and incident extracts restricted. Never attach raw production faults, credentials, callbacks, query strings or report data to an issue.

## Release verification

For a failure **before the Windows deployment job**, inspect the hosted summary. Compare the tagged workflow, producer, shared revision, package contract, immutability and digest with [release provenance](../behavior/deployment.md#from-tag-to-receipt). If scratch selection fails check `RUNNER_TEMP` and the account's `LocalApplicationData` for writable NTFS.

- Retry publication only with the original qualified producer artifact. Never replace published assets. Changed bytes require a new authorized tag.
- After publication preserve the immutable Release and digest. The deployment job can reuse them after the Actions artifact expires. [Check host state first](#deployment-failure-and-explicit-recovery). [Release orchestration](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/shared-release-orchestration.md)

## Deployment failure and explicit recovery

Stop further releases. Do not restart IIS until the state is understood. Save the job log and `deployment-summary.json` if available. On the affected host, inspect native ProgramData `clc-ssrs-web\Deployment\state.json`, the relevant `attempt-<ID>` directories and IIS. Preserve the receipt, pending record, backups and failure evidence. Never clear a pending attempt by editing records, adopting again or copying files manually.

| Observed state | Next action |
| --- | --- |
| Download, verification, staging or external validation failed with no pending cutover | Correct the reported issue, including any named setting in `Config\application.json`. Both targets require `Portal:Diagnostics:ShowDetailsInBrowser=false`. Rerun only the failed deployment job against the same immutable release. |
| Shutdown or backup interrupted before replacement, `pending.backupSha256` null | Verify files intact and inspect prior IIS states. The toolkit attempts to restore IIS automatically. After correcting the cause retry the failed job against the same release to reconcile interrupted shutdown. To restore only the recorded IIS state use [explicit restore](#prepare-for-explicit-recovery). |
| `RecoveryRequired` or pending backup digest present | Files may have changed. Preserve the verified backup, correct the cause and [prepare for recovery](#prepare-for-explicit-recovery). Choose **one** of restore or authorized repair forward. A normal retry is blocked. |
| Final receipt write uncertain, conflicting evidence or unreadable state | Stop. The toolkit attempts to disable startup and stop IIS on an unconfirmed cutover. Confirm actual site, pool and worker state. Have the administrator resolve storage and reconcile the receipt and pending attempt before selecting a path. Never infer success from a running site. |
| Successful receipt with no pending attempt | Explicit restore requires an unresolved attempt. For a replacement release, use a new authorized higher version. Preserve the previous backup. |

### Diagnose readiness

| Result | Check |
| --- | --- |
| `TlsFailure` | Hostname, certificate, private key, chain and HTTP.sys listener. Keep TLS verification enabled. |
| `LocalConnectionFailure` | Binding and active local interfaces. |
| `IdentityMismatch` | [Expected application, release, commit and environment](releases.md#verify-the-release). |
| HTTP 500 or 503 | [IIS, startup events and logs](#startup-troubleshooting-and-deployment). |

### Prepare for explicit recovery

1. Reserve an exclusive maintenance window. Verify no deployment, commissioning or other recovery is running or queued. Match the host and target to `host.json`. Check the unresolved `pending.attemptId` in `state.json` against the failure evidence. A repair job may have its own attempt ID. Use the **pending** one.
2. For file recovery confirm site and pool stopped, both startup flags disabled and zero workers. If hosting or shutdown is uncertain, have the IIS administrator stop both and confirm process exit before proceeding. Retain in-process hosting. Check the selected version works with current configuration, keys, SQL and dependencies. [Subscription rollback precautions](subscriptions.md#rollback)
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

Resolve unrelated findings before proceeding. A pending backup normally reports `RecoveryRequired`. A pending attempt without a backup digest can still report ready. Keep this session for either [restore](#restore-the-prior-state) or [authorized repair forward](#repair-forward).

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

Expect `Deployed` and a new receipt referencing the original backup. [Confirm recovery](#confirm-recovery).

### Confirm recovery

Recheck `state.json` for cleared pending state and the expected receipt. Repeat [Validate](releases.md#validate-the-host). For a running release, verify one worker, startup flags, exact readiness and [client and service checks](releases.md#verify-the-release). Preserve the original attempt. On failure keep the host isolated, retain the new evidence and reassess the durable state. Application recovery leaves Config, Keys, Logs, SQL and delivery state to their separate procedures. [State transitions](../behavior/deployment.md#cutover-and-recovery-state) · [Toolkit recovery](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/deployment.md#retry-and-recovery)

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
5. Return to [runner registration](../clc-deployment.md#3-register-or-verify-the-github-runner) for a fresh token. Choose Windows service operation during configuration, then verify the service. [GitHub Windows service setup](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/configure-the-application?platform=windows)

<a name="startup-probe-and-failure-handling"></a>

## Persistent file logging

1. Check native ProgramData `clc-ssrs-web\Logs` for the local date, including numbered files. Confirm [file output and category levels](README.md#persistent-file-logging). If disabled, look in protected hosting stderr.
2. If startup failed before file logging, inspect sanitized hosting stderr and Windows Application events. For a failed file probe check worker Modify access, locks and free space. Runtime write failures use filtered stderr until file writes recover. Keep routine IIS stdout off.
3. For unexpected growth check retention, traffic and Debug logging. Cleanup runs on startup and rollover with activity. A final event or batch can exceed the size threshold. Verify a single writer and non-overlapping recycle. [Rollover, fallback and flushing](../behavior/logging.md#startup-probe-and-failure-handling)

<a name="live-iis-acceptance"></a>

[Controlled IIS checks](../live-acceptance.md#live-iis-acceptance)

## Detailed SSRS diagnostics

1. Start with the browser Reference. Search the protected ProgramData `clc-ssrs-web\Logs` files for it, `Portal failure` or the operation. Match Trace and SOAP references across shared requests. Default `SsrsPortal` Debug logging already includes bounded failures when `DetailedFailuresAtDebug=true` (the default). Treat them as sensitive.
2. If Debug is disabled and more detail is approved, edit the existing `Portal:Diagnostics` object in protected `Config\application.json`. Set `Enabled=true` to promote details to Warning. Leave `ShowDetailsInBrowser=false` on every deployed host. Preserve the other settings. Restart or recycle after editing.
3. Only for authorized **local Development** tests on authenticated staff loopback requests, set `ShowDetailsInBrowser=true` and restart [the local process](../../README.md#run-locally-against-dev-ssrs). For Visual Studio's `https` profile register `https://localhost:7108/signin-oidc` instead of the command-line port. Use `UseMock=false` and `TestAuth=false` for real services.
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

For an unavailable catalog after sign-in check `Operation: GetProperties` on the management endpoint. HTTP 200 with `GetPropertiesResponse is missing required Values` indicates a contract problem. HTTP 500 with `rsAccessDenied` indicates SSRS permissions. These are diagnostic examples.

<a name="diagnostic-disclosure-and-limits"></a>

[Diagnostic disclosure and limits](../behavior/logging.md#diagnostic-disclosure-and-limits) · [Live logging checks](../live-acceptance.md#live-iis-acceptance)
