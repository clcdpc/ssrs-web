# Subscription execution and delivery guarantees

[Provisioning and maintenance](../operations/subscriptions.md) · [Schedule options](../operations/subscriptions.md#configuration-bounds-and-scheduling) · [Delivery incidents](../operations/subscriptions.md#execution-links-and-delivery-outcomes)

Subscriptions run in the .NET 10 ASP.NET Core/IIS application. Hangfire.AspNetCore + Hangfire.SqlServer dispatch durable, minute-based reconciliation to the `subscriptions` queue, with two workers by default. The dedicated `SsrsWeb` database stores definitions and occurrences under `[subscriptions]`, and Hangfire data under `[HangFire]`. Dapper handles application CRUD.

There is no separate worker, Windows Service, native SSRS subscription or output archive. `Subscriptions.Enabled=false` avoids SQL/Postmark connections and leaves reports available. The dashboard is disabled: ReportViewer is not an administrative policy.

## Schema and worker startup

[SubscriptionHosting](../../src/SsrsPortal/Subscriptions/SubscriptionHosting.cs) checks schemas in the storage factory before the server or recurring-job manager can use storage. Construction of hosted services precedes their start callbacks. A separate startup service ordered ahead of Hangfire would be too late.

The application migration uses a transaction/application lock, idempotent creation and an in-place upgrade from version 1 or 2 to version 3. Unsupported versions fail. The pinned Hangfire script installs version 9. Non-Development environments, including Production and Staging, verify both versions at enabled startup. They never perform runtime DDL or automatic upgrades.

Startup validates configuration and application schema 3. Only in Development, with no Hangfire version row/table, it calls Hangfire 1.8.25's public `SqlServerObjectsInstaller.Install`. It reuses one readiness connection for checks and installation, then verifies Hangfire version 9 before exposing storage to the server or recurring-job manager.

Existing version 9 skips installation. Repeat starts preserve data and need no DDL permissions. Other versioned schemas fail, even in Development; upgrades require a reviewed administrator migration. Concurrent first starts use Hangfire's transactional installation lock. The application never installs `[subscriptions]`.

The [worker](../../src/SsrsPortal/Subscriptions/SubscriptionJobs.cs) accepts the old two-argument job for eligible unclaimed work and defers to newer claims. Old workers use incompatible claim rules, and v1 cannot load the new signature. Drain them before migration.

Hangfire checks cancellation every second and has 30 seconds for shutdown within the [IIS shutdown budgets](deployment.md#from-tag-to-receipt). Unfinished work survives in SQL. [IIS hosting](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/?view=aspnetcore-10.0) · [Always-running Hangfire](https://docs.hangfire.io/en/latest/deployment-to-production/making-aspnet-app-always-running.html)

## Occurrences, claims and recovery

[Schedule calculation](../../src/SsrsPortal/Subscriptions/SubscriptionSchedule.cs) · [SQL store](../../src/SsrsPortal/Subscriptions/SqlSubscriptionStore.cs) · [Schedule tests](../../tests/SsrsPortal.SubscriptionTests/ScheduleTests.cs)

Creating/editing a recurrence starts at its next occurrence at or after the change; it never backfills before creation. Unchanged schedules retain their next due time. Pausing cancels pending work. Resuming starts from now; a one-time occurrence without an expired end may catch up once. Recipient/parameter edits cancel pending older revisions and fence rendering work before send. Subscription/occurrence uniqueness prevents resuming or editing from resending the same one-time occurrence.

After a prolonged outage, reconciliation selects the **latest** eligible missed occurrence and advances to the next normal occurrence. It supersedes abandoned unsent older/retry work under the execution gate. Active workers keep their gate and are not concurrently replaced. Repeated dispatch, enqueue, restart or reconciliation cannot duplicate occurrence rows or deliver one subscription concurrently.

Dedicated unpooled application connections tie session-owned SQL locks to physical sessions. Hangfire uses separate storage connections. No second timer or scheduling service runs alongside it.

Each dispatch atomically claims up to 100 available occurrences, excluding outstanding claims and subscriptions whose execution lock is held. The dispatcher records the Hangfire job ID on the matching claim after enqueue. The recovery window is 30 minutes or twice `ExecutionSeconds`, whichever is longer. After that window, the dispatcher keeps the claim while its job is Enqueued or Processing in the configured Hangfire SQL storage. A missing or terminal job can be replaced. A matching queued job can still start after expiry until a dispatcher replaces its ID. Pickup checks ownership under the existing SQL lease and clears the claim when the attempt starts. If pickup finds the lock busy, it makes only its matching claim eligible for the next dispatch after the lock is free. The lock protects slow workers for their entire session. After session loss, the next dispatch can recover running work. The send marker determines whether recovery may retry preparation or must record **Unknown**. Retries keep their original backoff.

If Hangfire declines a job, dispatch releases that claim by ID. A storage exception leaves the outcome ambiguous, so the claim survives for pickup or expiry. A crash before enqueue also recovers at expiry. Logs identify declined or ambiguous enqueues, claim replacements and recovery of abandoned running executions. Debug logging shows jobs that could not acquire a lease. Repeated replacements can indicate lock contention, missing jobs or unconfirmed enqueues. Check Hangfire queue age and worker availability.

## Authorization and report preparation

Validated Entra `TenantId` + `UserObjectId` authorize every management operation. Validated email/preferred_username refresh informational `UserEmail` when available; browser owner fields are ignored. POST/PUT/DELETE retain antiforgery and Staff authorization. Paths are checked against the current catalog before save, during execution and before delivery. Revoked owners cannot create, update or resume subscriptions.

Each configurable parameter stores Use Default (no frozen values) or explicit values. Missing, explicit null, blank and selected multivalues retain ParameterService semantics. SSRS reevaluates defaults and cascades on every execution. Unattended execution reuses SOAP resolution/load/set/info/render and export MIME/signature/size checks. It has its own bounded deadline and reserves no interactive ReportSession.

Background SOAP fault content is suppressed. Execution diagnostics/job logs contain stable codes and IDs, never output, parameter values or recipients. User-driven parameter previews retain interactive diagnostic policies. Protect logs and disable query/body tracing.

Workers check the owner's tenant before preparing a report and again before recording the send marker. A denied occurrence ends as **Failed** with `owner-tenant-not-authorized` and receives no retry. Definitions and execution history are retained. An interrupted occurrence with an existing send marker still recovers as **Unknown**.

The final owner gate stays held through provider acceptance/outcome recording. Revocation waits for an admitted send to finish. Once the procedure succeeds, later deliveries cannot pass the gate. It cannot recall accepted messages. A lock/timeout error means revocation failed to complete; investigate and retry. No Microsoft Graph credentials or administrative web UI are involved.

## Provider boundary

The [Postmark adapter](../../src/SsrsPortal/Subscriptions/PostmarkDelivery.cs) disables redirects, cookies and open/link tracking. A 6 MiB attachment ceiling leaves space for base64 and bounded text within the [10 MB Email API limit](https://postmarkapp.com/developer/api/overview).

Local inspection found `Clc.Postmark.Api` 1.0.2's public Send methods synchronous, with no cancellation-token contract. A minimal async, fixed-endpoint adapter instead provides bounded cancellation and explicit ambiguous outcomes, without its extra REST client. It follows the [Postmark Email API contract](https://postmarkapp.com/developer/api/email-api). Hangfire's old transitive Newtonsoft.Json floor is overridden with patched 13.0.4; security auditing remains enabled.

The worker commits its send marker before HTTP and disables automatic Hangfire retries for delivery. A crash even just before transmission can therefore leave an Unknown result. This favors avoiding duplicate email over automatic recovery. Explicit 429 rejection permits bounded retry. Other uncertain outcomes require [operator inspection](../operations/subscriptions.md#execution-links-and-delivery-outcomes).

Known pre-send transient failures and explicit HTTP 429 rejections retry with bounded exponential backoff (2 and 4 minutes at the default attempt limit, then 8 and 16 if configured), up to `MaxAttempts`. Uncertain transport failures, malformed/oversized success replies, server failures and interrupted sends are **Unknown and never automatically resent**.

## Links and attachments

Link and combined delivery check the portal's encoded byte limits and round-trip the resolved inputs through the report link parser at creation, editing, resumption and execution. If a dynamic default fits the byte limits but cannot be reproduced, the execution fails before rendering or delivery with diagnostic `report-link-inputs`. Choose fewer or shorter inputs, or attachment-only delivery. Remove the former `Subscriptions:MaxLinkCharacters` setting before upgrading. [Report link hosting and migration](../operations/README.md#report-link-hosting)

Links use permanent portal catalog routes, effective visible inputs, case-sensitive repeated keys, null suffixes and URL encoding. Opening them runs fresh data and requires normal Entra/catalog authorization. SSRS metadata cannot distinguish literal hidden defaults from expressions. Any hidden effective input therefore disables link/both delivery with feedback; attachment-only remains available. Oversized/unrepresentable links fail before send, including defaults that grow after creation.

Attachment recipients need no portal authentication to open delivered bytes. Output stays only in bounded processing memory, never archived in SQL or on disk.
