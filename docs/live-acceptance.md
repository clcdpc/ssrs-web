# Live acceptance

Use approved test accounts, data and maintenance windows. Keep evidence restricted. For a routine release, [verify the deployment](operations/releases.md#verify-the-release) and record outstanding acceptance separately. Do not exercise failures on Production.

Record the target, release and evidence for each applicable milestone independently. Keep unavailable checks open.

1. **Initialized or adopted** — retain Preview and Initialize summaries, host records, IIS and storage observations. Verify read-only Preview and the [fresh or adopted result](clc-deployment.md#5-preview-and-initialize-iis).
2. **Validated** — retain the ready status and manual evidence for permissions, bindings and IIS state.
3. **Deployed** — retain the receipt, immutable digest, worker identity, startup and exact HTTPS results for each hostname. Exercise every sign-in origin through the client route.
4. **Accepted** — record results for the [application gates](#live-gate-checklist), [Entra](#live-entra-acceptance), [link boundaries](#report-link-boundaries), [IIS and logging](#live-iis-acceptance), [upgrade and recovery](#controlled-dev-recovery-acceptance) and enabled services.

## Live gate checklist

| Gate | Required live evidence |
| --- | --- |
| Entra tenants + ReportViewer | Staff in two approved tenants; unknown tenant, missing role and group claims alone denied; role-authorized overage accepted; missing-role overage denied; consent/assignment/cookie/CSRF/callback/recycle tested |
| AD service account + SSRS | The approved IIS worker identity accesses SSRS. User!UserID observes the shared identity. Prompted/broken reports are visible and fail gracefully |
| Page 2 | Approved multi-page report, same SSRS execution, previous/next/last and unknown/known count behavior |
| RenderStream | Actual chart/image/CSS and subreport streams; browser network contains only portal-origin resource routes; unknown renderer URL variants fail closed |
| Interactions | Verify recognized single-level/nested expand/collapse with the actual DEV renderer, owner isolation, stale-action rejection, synchronization without replay and private failure diagnostics; sort/drillthrough/maps stay inert |
| Isolation/cancellation/expiry | Two real users sharing one AD service account, each other's tokens denied for every route; cancelled/aborted export, idle expiry and server-side timeout behavior |
| Fidelity/accessibility/load | Staff checks values, wide tables, chart/subreport, styles, all four usable exports, assistive technology focus, long reports, memory and concurrency |
| Catalog and SSRS execution | Approximately 4,000 real items browse with root/ancestor metadata calls only; sample custom code, datasets, external images, non-SQL sources and subreports execute according to SSRS; aliases retain native defaults; removed reports fail at SSRS or after metadata refresh |
| Global blocklist | Same catalog for both tenants; direct report/folder blocks hide descendants/search and deny old IDs/parameter requests/runs; unblocked parents/aliases can use blocked dependencies; aliases blocked separately; hidden roots/ancestors excluded; recycle clears sessions |

Check [workspace behavior](behavior/report-workspace.md#acceptance-status), [expand/collapse and layout](behavior/report-expand-collapse.md#live-dev-acceptance), [branding](behavior/ssrs-branding.md#live-acceptance) and [IIS link boundaries](#report-link-boundaries). Complete the focused [logging and IIS checks](#live-iis-acceptance). For enabled optional services, verify worker-account SQL access and TLS, then complete the [SQL monitor](#sql-catalog-monitor) and [subscription](#subscription-delivery) checks as applicable. Known-record date boundaries remain [open](date-parameter-boundary-acceptance.md).

[SSRS HTML device information](https://learn.microsoft.com/en-us/sql/reporting-services/html-device-information-settings?view=sql-server-ver17) defines HTMLFragment and Section; [protocol fixtures](../tests/SsrsPortal.Tests/Fixtures/README.md) define wire expectations. Mock tests and nonempty-byte checks do not establish live fidelity or infrastructure acceptance.

## Live Entra acceptance

Test real identities in two approved tenants, an unknown tenant with a role, an approved tenant without one, group claims without the role, an eligible group assigned the role, and overage with/without the role. Verify per-tenant consent/assignment and secure IIS callbacks, cookies and CSRF. Authorized tenants must see identical catalog IDs/results, with sessions isolated by normalized `tid:oid`.

Test tenant removal plus recycle. Test role deassignment after sign-out/new sign-in, and separately verify the existing-cookie lifetime. Complete the direct-policy and SSRS-delegation [application gates](#live-gate-checklist). Synthetic checks do not close them.

## Report link boundaries

**Live IIS acceptance remains open.** Use a safe test report and non-sensitive inputs through the deployed HTTPS hostname.

1. Open a copied link in a fresh signed-in tab and open a delivered subscription link. Verify repeated values, explicit nulls and encoded Unicode. Test the exact portal query limit with room under the combined cap. Add one ASCII byte and verify copying or saving is refused.
2. Isolate the combined cap. At defaults, a 2,048-byte escaped path, `?` and a 2,047-byte query total exactly 4,096 bytes. Add one query byte. The query still fits, but the portal must refuse the 4,097-byte link. Open that manually extended URL directly and record how the deployed endpoint handles it.
3. Check IIS independently. With a short path, extend the query past the effective IIS query limit. With an empty query, extend the path past the effective IIS URL limit. Inspect the IIS logs for 404.15 (query) and 404.14 (URL) respectively. Record escaped path, query and combined byte counts and the observed status for each case. Omit input values.

Include percent, plus, question-mark and Unicode report names. Check [effective site and proxy limits](operations/README.md#report-link-hosting).

## Live IIS acceptance

Complete these checks under an authorized DEV host procedure; synthetic file tests do not prove live ACL or IIS behavior.

1. Verify effective Config read/traverse and Logs create/append/rotate access under the actual regular AD pool identity. Confirm it cannot modify Config or the ProgramData application root and is not a local administrator.
2. Confirm one worker and non-overlapping recycle. Verify early bootstrap entries in hosting stderr, then configured readiness/startup entries in the ProgramData Logs sibling, outside the website and release directories. Early entries must not be replayed into files.
3. Correlate a browser Reference with Trace/SOAP-reference log fields. Confirm useful bounded failure details while credentials, cookies, authorization headers, tokens, raw callbacks, outgoing SOAP requests, and successful report output remain absent.
4. On an isolated DEV log directory, exercise permitted size rollover, local-date rollover after midnight, and age retention. Confirm recent same-day archives remain, restore normal limits, and do not modify operational evidence timestamps.
5. Recycle and replace a release. Confirm normal shutdown flush/append, handles close, logs persist, and report sessions are discarded as documented.
6. In a controlled outage, verify unavailable Logs fails startup with safe process/hosting output and runtime write failures use filtered fallback output then recover after access/free space returns. Keep routine IIS stdout and request/body tracing disabled.

Verify the worker can still use the persistent [DPAPI key ring](operations/README.md#persistent-data-protection-keys) across recycle. Deploy a newer authorized release in DEV and check the retained prior Application backup and persistence of Config, Keys and Logs under the same worker profile.

## Controlled DEV recovery acceptance

Use an approved DEV acceptance window on an already commissioned DEV host with a known-good prior release. Confirm the test can be isolated from staff traffic, scheduled work and other deployments. Leave the recovery check open if that isolation is unavailable.

1. Run the approved readiness-failure scenario within the reserved window. Preserve the failed attempt ID, local evidence and observed IIS state.
2. Verify the retained backup for the prior release.
3. Confirm read-only **Validate** reports a pending cutover. Preserve the state and original attempt until recovery completes.
4. Resolve the test-induced failure before restoring the prior release. Match the failed attempt to `pending.attemptId` and use that ID and a nonsecret reason. [Explicit recovery procedure](operations/troubleshooting.md#deployment-failure-and-explicit-recovery)
5. Verify the recovered managed files, IIS startup state and exact readiness for the prior release. Retain the original attempt evidence.

## SQL catalog monitor

Complete the [schema, TLS, permissions and query checks](behavior/catalog-monitor.md) before enabling in DEV. In controlled DEV verify item add/delete/rename/move/hidden changes, direct/shared source edits and moves, relationship changes and credential rotation. Record snapshot duration, rows, bytes, SOAP call counts and detection-to-refresh latency. Repeat qualification after SSRS upgrades. Verify no SOAP traffic on unchanged polls, one coalesced refresh after changes and [recovery after failed polls](behavior/catalog-monitor.md#polling-invalidation-and-recovery).

## Subscription delivery

Follow [DEV provisioning](operations/subscriptions.md#deployed-host-subscription-provisioning) with isolated recipients and data. Before declaring DEV acceptance, use the separate administrator-managed setup artifact and verify the following.

1. Migrations, TLS and least-privilege runtime/operator roles on dedicated DEV `SsrsWeb`. Confirm Hangfire version 9, application schema 3, restart persistence and no production runtime DDL.
2. Actual IIS identity and enabled startup configuration. Exercise query-default dates; explicit, null, blank, multiselect and cascading parameters; hidden-input restrictions; all delivery modes/formats; recipient normalization; attachments; and canonical links under real authentication.
3. Schedules in the selected zone and across DST; pause/resume/edit; recycle/stop/restart without an interactive user; latest missed occurrence recovery; and multiple instances, if deployed. Exercise stop, recycle, deployment and cold start with work in flight.
4. Revocation during rendering and provider acceptance; reinstatement while paused; transient rejection retries; and ambiguous outcomes that stay Unknown and are never automatically resent.
5. Bounded logs with codes/IDs but no output, parameter/recipient content, tokens or provider secrets. Verify durable history, owner audit and rollback preserving definitions/backups.

SQL integration suites use GUID-named isolated local databases, never operational `SsrsWeb`. Without required Windows/local-SQL access, cases are **skipped or inconclusive, not passing**. Mock delivery and synthetic SQL do not prove live SSRS, IIS, Postmark delivery or inbox receipt.
