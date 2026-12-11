# Logging and troubleshooting

[Back to operations](README.md)

## Release verification

A failure before the Windows deployment job usually concerns the tagged source, producer job, package contract, shared source pin, release immutability or published digest. Check the hosted job summaries and the [release and toolkit reference](README.md#release-and-toolkit-reference). Keep published assets immutable. If a built release needs new bytes, qualify a new permitted tag.

The `v0.1.0-dev.1` publication job failed while downloading its qualified Actions artifact. Upstream reproduced HTTP 415 with `Accept: application/octet-stream` and received HTTP 302 with `Accept: application/vnd.github+json`. The beta.19 correction downloaded and verified that exact artifact. Full consumer publication, deployment and live application acceptance with beta.19 remain pending. [Failed publication job](https://github.com/clcdpc/ssrs-web/actions/runs/48710213645/job/149736577176) · [Upstream diagnosis and correction](https://github.com/clcdpc/clc-deployment/pull/32)

Hosted package creation, publication and routing use the pinned toolkit's scratch selector. It verifies that `RUNNER_TEMP` is writable NTFS and falls back to the runner account's `LocalApplicationData` if needed, including when the temporary volume uses ReFS. If selection fails, check both locations for writable NTFS. [Pinned scratch selector](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/tools/HostedScratch.ps1)

## Persistent file logging

`Clc.Logging` 0.1.0-beta.2 supplies reusable NLog setup and Microsoft `ILogger<T>` integration, with `Clc.Configuration` 0.1.0-beta.5, NLog 6.2.2 and NLog.Extensions.Logging 6.3.0. ssrs-web owns the SafeLogLayout output sanitizer and registers one configured NLog path. No nlog.config is required. There is no appsettings fallback, logging environment override, arbitrary log path or hot reload.

DEV and Production write to `clc-ssrs-web\Logs` under their respective native Windows ProgramData known folders. Config and Logs are siblings outside website/release directories and survive deployment and recycling. Logging can create Logs if permitted. Administrators should provision it first so the service needs no write access to the ProgramData application root.

Files use local dates: `ssrs-web-2026-11-01.log`. Extra files use numbered suffixes, such as `ssrs-web-2026-11-01.001.log`. Entries start with a millisecond timestamp, UTC offset, severity and category. Message, template, JSON properties/scopes and any exception details follow; `---` separates entries. Events use this single text format without routine duplicate files. UTC offsets distinguish repeated daylight-saving hours.

Defaults in the external application.json:

```json
"Logging": {
  "File": { "Enabled": true, "MaxFileSizeBytes": 52428800, "RetentionDays": 30 },
  "LogLevel": {
    "Default": "Information", "SsrsPortal": "Debug", "Microsoft": "Warning",
    "Microsoft.AspNetCore": "Warning", "Microsoft.AspNetCore.Authentication": "Warning",
    "System.Net.Http.HttpClient": "Warning"
  }
}
```

Named levels Trace through None are accepted. Numeric or unknown levels fail safely. Daily rotation is automatic. **When reusing an existing `application.json`, remove the rejected legacy `Logging:File:Rotation` key**, including `"Rotation": "Daily"`. Change `Deployment.ConfigurationRevision` with the edit. Size bounds are 1 KiB–1 GiB and retention is 1–3650 days, even with file output disabled. Optional `MaxArchiveFiles` accepts 1–10000. Omitting it preserves ssrs-web's historical unlimited archive count with age-based retention, overriding the shared package's count default. Unsupported options (including paths), empty/null option objects and malformed values stop startup without echoing values. Restart or recycle a running deployment after changes. `Enabled=false` sends configured events through SafeLogLayout to native stderr and skips persistent-file readiness without creating a log file.

NLog rolls dates on the first event after midnight and rolls size without restarting. One bounded event or flushed batch may exceed the 50 MiB threshold before rollover. Age cleanup covers matching files, including same-day archives, at startup/rollover as events arrive. Bootstrap does not touch files or delete archives; configured retention applies only after loading the authoritative snapshot. No separate service cleans up while the app is idle/stopped. Restarts append to existing files, including the latest numbered same-day file after size rollover. Existing logs remain in place across deployment. Disk use depends on traffic; monitor free space and tune category levels.

The application wraps the package's file-to-stderr fallback route in a native NLog async queue: 256 events, blocking overflow, batch size 1 and 10 ms between batches. NLog precalculates SafeLogLayout on the producing thread while request secrets and scopes exist, for both destinations. Fatal startup and normal shutdown allow five seconds to flush. OS crashes, forced kills or IIS timeouts can still lose queued events.

Before external configuration finishes loading, bootstrap and startup failures go only to sanitized stderr. Those early records are never replayed into persistent files. After registration, enabled file logging must pass an application-owned readiness probe before host construction or serving requests: emit a unique nonsecret Info marker through the native configured pipeline, flush, then verify the marker in a bounded tail of the actual current-day file (including size suffixes). Microsoft category settings such as `None` cannot suppress this check; directory creation or stderr fallback cannot satisfy it. Failure intentionally stops startup with guidance to check Logs permissions, locks and disk space. Runtime file failures instead fall back through SafeLogLayout to native stderr and retry files on subsequent events; recovery resumes persistent output without routine duplication. The former custom fallback warning banner is no longer emitted. Retain hosting stderr if fallback records are required. IIS stdout is not the normal destination.

Use one IIS worker and **disable overlapped recycling** (`recycling.disallowOverlappingRotation=true`). The old worker must drain and close files before its replacement writes. Allow shutdown time for request/background-service draining and log flush. Recycling invalidates in-memory report sessions. Web gardens, overlapping workers and farms require coordinated file targeting/retention and distributed sessions before use. NLog's core file target supports one writer here.

### Startup troubleshooting and deployment

Use the [SSRS Web Deployment and Commissioning Guide](../clc-deployment.md) for Preview, Initialize and read-only Validate. If the host shell cannot start, check `pwsh` resolution under the runner service's identity and effective PATH. [Runner service verification](../clc-deployment.md#4-verify-the-runner-service)

If hosted admission reports broader variables, remove both commissioning variable definitions from repository and organization scope, including empty definitions. For `Clc.RuntimeIdentity`, verify the selected target environment's `CLC_RUNTIME_ACCOUNT` and check the local pool identity and effective Windows logon rights after credential setup. [GitHub configuration](../clc-deployment.md#1-verify-github-configuration) · [IIS pool identity](../clc-deployment.md#configure-iis)

For a blocked Preview, use the toolkit's sanitized findings in the workflow summary. For `Clc.UnsafePath`, `Clc.IisUnavailable` or `Clc.HostingUnavailable`, inspect the resource and prerequisite named in the finding. For `Clc.HttpsBinding`, check the selected certificate and any competing IIS or HTTP.sys registration. For `Clc.IisPrerequisite`, check the `Web-AppInit` role service and local IIS prerequisites. [Upstream Preview troubleshooting](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/setup-guide.md#investigate-a-blocked-preview)

For `Clc.IisEnvironment`, inspect the selector and scope named in the finding. After a machine-level selector change, IIS services or the server may need a restart during scheduled maintenance before deployment or recovery. Handle dedicated pool changes through normal pool maintenance. [Upstream environment troubleshooting](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/setup-guide.md#investigate-a-blocked-preview)

The earlier DEVWEB pilot observed native IIS hard links and Hosting Bundle directory streams. Beta.12 added support for these native resources. Managed storage still requires its stricter link and stream policy. [Toolkit filesystem policies](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/contracts.md#filesystem-policies)

After a fresh Initialize failure, check the local scaffold and both deployment records. `Clc.ExistingResources` means existing files or IIS resources lack a matching completed initialization record. Preserve the resources for operator reconciliation. The toolkit permits `Unknown` or `Unavailable` only for the fresh unbound site's runtime state during initialization when the other safety checks pass. After configuring the site, resolve any indeterminate runtime state before validation, deployment or recovery. For already initialized DEVWEB, start with read-only Validate. [Existing managed hosts](../clc-deployment.md#existing-managed-hosts) · [Historical beta.12 reconciliation](../clc-deployment.md#reconcile-a-failed-devweb-initialization) · [Upstream failed initialization procedure](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/setup-guide.md#reconcile-a-failed-fresh-initialization)

Check hosting stderr first when application.json is missing or invalid: bootstrap runs before configured logging and is stderr-only. Parser/binder failures identify the file/section without secret-bearing JSON inner exceptions. After logging registration, Logs retains useful sanitized hosting/dependency failure chains; the outer fatal handler avoids rendering an already logged exception twice and exposes only a sanitized exception to hosting. Check normal IIS/Application event/hosting output for failures before managed code runs (Hosting Bundle/ANCM), or before host/log-directory selection. If Logs is unavailable, safe fallback output reports the logging failure. Fix permissions, locks or free space before restarting.

Deployment replaces the managed Application files and preserves external Config, Keys and Logs. The single worker drains before recycle. [Release and toolkit reference](README.md#release-and-toolkit-reference)

`Clc.InsufficientAccess` identifies missing deployment-account prerequisites. Inspect the path and operation reported by Validate. If IIS startup or application use reveals a worker permission problem, check the actual pool identity and its access to the affected resource through approved host maintenance. Verify log creation, rollover and user-scope DPAPI under that worker during live acceptance. [Post-initialization permissions](README.md#post-initialization-ntfs-permissions) · [Persistent keys](README.md#persistent-data-protection-keys)

## Deployment failure and explicit recovery

Record the failed attempt ID, observed IIS site/pool/worker state, and safe workflow summary. Preserve the protected local deployment records, staged package, verified backup, configuration and keys. Freeze competing IIS, filesystem and deployment changes. Investigate dependency and worker failures before attempting recovery. Unknown helper or worker lifetime, unrecognized live files, or missing/corrupt required backup needs manual reconciliation.

On the affected server, open an elevated stable x64 PowerShell session at version 7.6.6 or newer within 7.x. Use the pinned toolkit or a reviewed, immutably pinned successor that supports the recorded host, package and journal formats. Support for the `PreparingRecovery` journal starts with beta.10. Set the variables to the actual module manifest path, target ID, configured IIS identity, unresolved attempt ID and a nonsecret incident reference. [Consumer pin](../../.clc/release.json) · [Upstream record formats](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/contracts.md)

```powershell
Import-Module $reviewedToolkitManifest
Restore-ClcIisDeployment -ApplicationId ssrs-web -TargetId $targetId `
    -ExpectedRuntimeAccount $runtimeAccount -RuntimeEnvironment Production `
    -AttemptId $failedAttemptId -Reason $incidentReference
```

HTTPS preflight checks every binding and its certificate. Local TLS readiness uses the binding's hostname and normal certificate validation. For binding findings, check every hostname, port, SNI setting, certificate and competing site. For readiness failures, inspect the protected per-endpoint diagnostics. Check local IIS listener addresses for `LocalConnectionFailure` and the selected certificate and chain for `TlsFailure`. Confirm each intended hostname externally during acceptance. [Upstream local HTTPS diagnostics](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/deployment.md#routine-deployment)

Deployment and recovery check free space on the application and deployment volumes for staging, backup, replacement files and journals as applicable. Requirements are combined when both paths share a volume. Capacity preflight reserves no space. For `Clc.InsufficientStorage`, free the reported capacity on the named volume while preserving the attempt and its evidence.

Before file-changing recovery, have the process owner release executable mappings and data views in the application tree that can survive worker shutdown. The toolkit checks for image conflicts during preparation. Its probe can miss blocking data views, which can require manual reconciliation after the recovery marker. [Upstream recovery procedure](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/deployment.md#operator-procedure)

While `PreparingRecovery` is pending and `before-recovery.json` is absent, correct the reported preparation failure and retry the same attempt ID once the prior validator's exit is established. An ambiguous intent, unconfirmed recovery commitment or still-pending attempt with `before-recovery.json`, `Recovering` or `Restored` requires manual reconciliation. Preserve the original attempt, backup, journals, pending state and ordering high-water mark. Keep all recovery markers in place.

Recovery verifies the prior release and backup when replacement could have started, validates the application against current external settings and checks exact readiness and inventory. A failed first installation can recover to an empty, stopped Application with startup disabled. SQL, deliveries, Config, Keys, Logs and the worker profile have their own recovery procedures.

If staging or recovery reports an ANCM lock conflict, compare the effective site policy with the qualified package or verified prior release. The published `web.config` must inherit the locked `shutdownTimeLimit`. Use explicit recovery for the pending attempt and a new authorized tag when revised package bytes are needed. [Upstream operator procedure](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/deployment.md#operator-procedure)

### Live IIS acceptance

Complete these checks under an authorized DEV host procedure; synthetic file tests do not prove live ACL or IIS behavior.

1. Verify effective Config read/traverse and Logs create/append/rotate access under the actual regular AD pool identity. Confirm it cannot modify Config or the ProgramData application root and is not a local administrator.
2. Confirm one worker and non-overlapping recycle. Verify early bootstrap entries in hosting stderr, then configured readiness/startup entries in the ProgramData Logs sibling, outside the website and release directories. Early entries must not be replayed into files.
3. Correlate a browser Reference with Trace/SOAP-reference log fields. Confirm useful bounded failure details while credentials, cookies, authorization headers, tokens, raw callbacks, outgoing SOAP requests, and successful report output remain absent.
4. On an isolated DEV log directory, exercise permitted size rollover, local-date rollover after midnight, and age retention. Confirm recent same-day archives remain, restore normal limits, and do not modify operational evidence timestamps.
5. Recycle and replace a release. Confirm normal shutdown flush/append, handles close, logs persist, and report sessions are discarded as documented.
6. In a controlled outage, verify unavailable Logs fails startup with safe process/hosting output and runtime write failures use filtered fallback output then recover after access/free space returns. Keep routine IIS stdout and request/body tracing disabled.

## Detailed SSRS diagnostics

Edit `Config\application.json` under the selected server's native ProgramData `clc-ssrs-web` directory. Merge the following into the existing `Portal` object, preserving the real endpoint, roots, policy and Entra configuration.

```json
"Diagnostics": {
  "Enabled": true,
  "ShowDetailsInBrowser": false
}
```

Change `Deployment.ConfigurationRevision` with every edit and restart the app or recycle its IIS pool. `DetailedFailuresAtDebug` defaults to true, capturing bounded SSRS failure details in default Debug application logs. `Enabled=true` promotes details to Warning when Debug is disabled. `Enabled` and `ShowDetailsInBrowser` default to false. Search Logs for `Portal failure`, the operation or the browser's Reference. Structured Trace and SOAP references link shared/background work to the originating request.

For local browser details, set `ShowDetailsInBrowser=true`. Select the HTTPS Development launch profile with a registered localhost OIDC callback, then restart Visual Studio's application process. Use `UseMock=false` and `TestAuth=false` for real SSRS/Entra tests.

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

Example: Entra sign-in succeeds and the portal opens, but catalog loading reports “The report service is unavailable.” Enable both flags for a local Development test and restart. Diagnostics can identify `Operation: GetProperties`, the full management endpoint, and either:

- HTTP 200 with `GetPropertiesResponse is missing required Values`.
- HTTP 500 with the actual `rsAccessDenied` fault and detail.

This distinguishes a contract mismatch from AD-account SSRS permissions. Later report failures identify their operation and underlying error in the same display/logs. These are expected diagnostics, not live-server test results.

After troubleshooting, set `Enabled=false` and `ShowDetailsInBrowser=false` and restart/recycle. Confirm the next error returns only the safe message and Reference, and retain or remove the sensitive logs according to operational policy.
