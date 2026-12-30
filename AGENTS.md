# SSRS Web agent guidance

## Scope and implementation

Before editing, read the request, relevant issues, approved decisions, documentation, source and tests.
Identify required changes, invariants and prohibited outcomes. For substantive or complex work, keep a concise
acceptance matrix mapping each requirement to implementation and verification evidence. Keep it in working
context or the report unless a tracked document is requested.

Resolve material ambiguities and conflicts before implementing affected behavior. Decide routine details
using settled decisions and local conventions. Preserve unrelated user changes and behavior outside scope.
Respect approved mockups, interactions, terminology and design decisions. Change workflows or remove
capabilities only within the approved scope.

Choose the smallest coherent solution that meets the full contract. Match safeguards and abstractions to risk.
Avoid speculative infrastructure, compatibility layers, redundant checks, broad rewrites and unrelated cleanup.
Fix common causes across equivalent in-scope paths. Check shared callers and interactions that already work.
Follow [.editorconfig](.editorconfig) and surrounding .NET, Razor Pages, native JavaScript, SQL, PowerShell,
testing, security and configuration conventions. Use braces for control flow wherever supported, even for one statement.

Use available Superpowers skills proportionately. Consider `brainstorming` for unresolved design,
`writing-plans` for complex implementation, `systematic-debugging` for defects, `test-driven-development`
for behavior changes, `requesting-code-review` for independent review, `receiving-code-review` to evaluate
findings and `verification-before-completion` before claiming success. Explicit instructions and approved
decisions take precedence over optional workflows. Keep routine and documentation work lightweight.
Avoid reopening settled questions, unrequested planning or architecture files, extra worktrees,
implementation agents, approval checkpoints and automatic review/fix loops. Optional tools never block feasible work.

## Branches, batches and delivery

- Fetch `origin` and branch from current `origin/master` for new work. Never implement directly on `master`.
  Use short-lived `codex/i<issue-number>-<short-description>` branches with the primary issue number,
  or `codex/<short-description>` without an issue. Continue follow-ups on the existing PR branch without
  renaming it or replacing the PR unless explicitly instructed.
- For an approved batch, identify dependencies and shared code first. Default to sequential work in one
  task, branch and PR. Keep each issue's scope and criteria traceable. Run focused checks as you go,
  then one consolidated review of the full diff and applicable broader checks on the combined result.
  Reuse valid evidence and keep the batch within its approved scope.
- Commit and push completed work. Open or update the PR against `master` unless another integration target
  is specified. Leave it open and unmerged. Merging, deploying, publishing, creating release tags and
  production operations each require explicit authorization.

## State and operation ownership

Give each mutable value one authoritative owner. Separate unsaved drafts, committed values and inputs behind
existing output. Derive display, validation, control availability and feedback from current state.

Tie initialization, cancellation, cleanup and disposal to the owning view, session or operation. Propagate
cancellation across async boundaries and distinguish it from failure. On overlap, navigation, refresh, retry
or failure, prevent stale responses from overwriting newer choices. Only the current operation can
re-enable its controls, even during cleanup. Prevent duplicate submissions and executions. Preserve valid input and focus
on recoverable errors. A failed follow-up refresh or notification must leave a successful primary result intact
and accurately reported.

Review lifetimes before adding flags, timers or exceptions. If two consecutive correction cycles uncover
additional blockers in the same subsystem, reassess the design and state ownership before patching again.
Look for the common cause, remove redundant state or serialize competing work where justified. This alone
requires neither a rewrite nor another approval.

## Reports and SSRS

Preserve the [report workspace contracts](docs/behavior/report-workspace.md) across Razor pages, APIs,
[shared browser code](src/SsrsPortal/wwwroot/js) and [report services](src/SsrsPortal/Services).

- Require authenticated staff from approved Entra tenants with `ReportViewer`. Preserve antiforgery checks.
  SSRS runs as the Windows process/IIS account. Resolve report and linked-report identities through the
  authorized catalog. Enforce `AllowedRoots`, `ExcludedPrefixes` and visible ancestry on every entry path.
  Raw paths and the read-only SQL monitor cannot grant access. Protect configured paths and sensitive
  diagnostics from unintended disclosure.
- Preserve folder, search, breadcrumb, history and legacy navigation. Keep canonical `/report/...` segment
  encoding, case-sensitive parameter names, repeated keys, `:isnull`, `portal:noExecute` and single-run
  behavior. Copy links from resolved visible selections, including unexecuted edits. Enforce encoded byte
  limits and exclude hidden inputs, credentials and session tokens.
- Let SSRS metadata govern types, dependencies, choices and defaults. Keep hidden inputs server-managed.
  Reject unknown, unsupported or unauthorized inputs. Share resolution and rendering logic across runs,
  links and subscriptions. Avoid hardcoding report names, parameter names or available values.
- Distinguish missing, unresolved, cleared, null, blank and multivalue inputs. Track explicit choices
  separately from dynamic defaults even when text matches. On initial load and cascading refresh, reevaluate
  affected defaults, retain valid explicit selections and clear or flag invalid ones according to the consumer.
  Never silently substitute an unrelated default for a required explicit choice.
- Preserve drafts and required-field feedback through validation. Check numeric, Boolean, text and date
  inputs, including seconds, precision and offsets. Verify when single selections and multiselect drafts commit.
  Wait for current dependencies before execution. Keep option collections complete within configured bounds.
- Bind output, paging, [expand/collapse](docs/behavior/report-expand-collapse.md), streams, printing and
  exports to the authorized execution, owner and revision. Preserve session expiry, cancellation and
  recovery. Stage replacements until ready. Keep prior output on failure and reconcile uncertain changes
  before retrying. Avoid replaying runs or toggles.
- Preserve sanitized HTML/CSS, script-disabled sandboxing, resource validation, deadlines and size limits.
  Keep inline PDF printing distinct from PDF, XLSX, DOCX and CSV downloads. Enforce applicable MIME,
  extension, signature and output constraints consistently across interactive and unattended paths.

## Subscriptions

Keep [subscription operations](docs/operations/subscriptions.md) and [implementation](src/SsrsPortal/Subscriptions)
aligned. Explicitly scope and regression-test any scheduling or delivery change across all affected paths.

- When disabled, keep UI, endpoints and jobs unavailable. Derive ownership from validated tenant and user
  object IDs. Preserve revocation, catalog and report checks. Enforce revision and observed due-time checks
  so concurrent edits cannot rewind dispatch or authorize stale work.
- Validate plain addresses, trim and deduplicate across To/Cc/Bcc, require a To recipient and enforce limits.
  Store explicit selections separately from Use Default. Reevaluate defaults and dependencies on each run.
  Keep bounded unattended execution independent of interactive sessions.
- Keep previews and execution consistent. Interpret inclusive local bounds in the selected zone and persist
  due times and occurrences in UTC. Preserve elapsed-minute intervals across DST. For daily, weekly and monthly
  calendar rules retain anchors, skip absent dates, advance gaps to the first valid minute and run repeated
  times once at the earlier UTC instant. Preserve separate five-field Cronos semantics.
- Preserve next due time when edits leave recurrence unchanged. Cancel pending work on pause and resume
  from now, respecting expiry and eligible one-time catch-up. Reconcile the latest eligible missed occurrence.
  Preserve SQL uniqueness by subscription and occurrence, Hangfire dispatch claims and exclusive execution
  across retries and restarts to prevent duplicate delivery.
- Recheck eligibility before sending. Require reproducible, bounded portal links with normal authorization.
  Hidden inputs preclude link and combined delivery. Attachments can be opened without portal access.
  Enforce format and size limits, keep output in bounded memory and never archive it. Keep recipients,
  parameter values, report content and SOAP fault details out of background diagnostics.
- Preserve the durable pre-send marker. Bound retries to eligible transient pre-send failures and explicit
  HTTP 429 rejections. Treat uncertain or interrupted sends as `Unknown`. Never automatically resend them
  or reset their markers. `Delivered` means Postmark accepted the message. Inbox delivery remains unconfirmed.

## Browser behavior and accessibility

Preserve portal branding and shared visual conventions. Prefer semantic HTML, native controls, Razor encoding
and safe DOM APIs. Match visible, accessible and submitted state, including disabled, hidden and conditional
fields. Provide accurate names, labels, instructions, field errors and status announcements. Check keyboard
order in both directions, visible focus, selection, dismissal and focus restoration when controls change,
dialogs close or async updates rebuild content.

For substantive UI work, inspect the running application at desktop and relevant narrow widths (about 390
and 320 CSS pixels). Check high zoom, limited height, long report names and labels, large choice sets and
realistic data. Keep actions reachable and content free of clipping, overlap and unnecessary horizontal
scrolling. Exercise dependent controls, dropdowns, multiselects and dialogs across entry points, including
loading, validation, failure and recovery. Report automated accessibility scans, responsive visual inspection,
actual browser zoom and manual assistive-technology acceptance separately.

## Regression testing and verification

Reproduce defects before production edits where practical. Add regression coverage for observable behavior,
including shared callers, equivalent entry points, passing controls, boundaries, rejection, recovery and
interacting operations. Control response order deterministically. Assert intermediate states, prohibited
outcomes and actual persistence where relevant. Match fixtures to the producer contract unless testing
invalid data. Use independent expectations. Never weaken, remove, skip or replace assertions just to pass.
Retain behavioral coverage when retiring obsolete implementation-specific tests.

Select checks by impact and repository requirements. Follow [README verification](README.md#verification)
using the [pinned SDK](global.json), locked restore and locked npm dependencies. Preserve required CI and
release gates. Report these evidence sources separately as applicable.

- Local .NET checks for [SsrsPortal.slnx](SsrsPortal.slnx), including [SOAP fixtures](tests/SsrsPortal.Tests/Fixtures/README.md).
- Isolated synthetic portal and [browser journeys](tests/browser) via [Test-Portal.ps1](scripts/Test-Portal.ps1).
  Use synthetic SSRS and delivery doubles. Keep ordinary tests off live services and never send real email.
- SQL Server integration via [Test-SubscriptionSql.ps1](scripts/Test-SubscriptionSql.ps1). Preserve both
  subscription suites' required case lists, discovery and passing TRX checks. Verify which cases ran.
  Report missing Windows/local SQL prerequisites as skipped or inconclusive and unavailable native IIS checks as NOT RUN.
- [Hosted CI](.github/workflows/verify.yml) with trusted same-repository contributor admission,
  GitHub-hosted `ubuntu-latest` application/browser checks and Chromium with native dependencies installed
  through locked Playwright. Preserve GitHub-hosted Windows compatibility, LocalDB, packaging and pinned
  deployment toolkit checks.

Keep manual accessibility, output fidelity and [live acceptance](docs/operations/README.md#live-gate-checklist)
distinct. Synthetic and local passes cannot establish DEV or production IIS, Entra/AD, SSRS, SQL or delivery
behavior. Perform live checks only with authorization. Leave open work pending its stated evidence, including
[monitor query and SSRS build compatibility](docs/operations/catalog-monitor.md) and
[known-record date boundaries](docs/date-parameter-boundary-acceptance.md). Parsing and SOAP checks cannot
prove report filtering.

## Deployment safeguards

- Preserve [tag-authoritative releases](.github/workflows/release.yml). Hosted qualification and immutable
  publication precede pinned shared deployment. Carry verified producer identity and the published digest
  through deployment. Record the effective release-specific NuGet lock digest from qualifying restore in the
  package manifest. Follow the [release and toolkit reference](docs/operations/README.md#release-and-toolkit-reference).
- Authorized DEV tags may select unmerged changes. Stable tags require protected `master` ancestry. Beta and
  RC publish artifacts only. Deployed DEV and Production both use the `Production` ASP.NET Core environment.
- Use shared channel-specific organization runner groups for host operations in [initialization](.github/workflows/initialize-deployment.yml)
  and pinned shared deployment. [Commission](docs/clc-deployment.md) from protected `master` in ordinary
  target environments with `deployment: false`, application-derived IIS names, stopped fresh resources,
  optional HTTPS bindings using installed certificates and read-only host validation. Set IIS credentials
  locally. Keep tag deployment unattended and tracked. Use explicit toolkit recovery for unresolved attempts.

## Documentation, artifacts and commits

Keep [README.md](README.md) current as the entry point and [operations](docs/operations/README.md) authoritative.
Update existing verification records where practical. Prefer concise Markdown with current contracts,
reproducible checks, source links and outstanding acceptance. Avoid PR diaries and screenshot galleries.
Preserve recorded results, decisions and instructions when removing evidence. Historical images remain in
Git history and CI artifact URLs are temporary.

- Keep screenshots under ignored `artifacts/` (normally `artifacts/browser/`). Upload temporary CI evidence
  as needed. Never commit routine or exploratory screenshots, screenshots solely proving a test passed,
  intermediate UI designs, task or PR screenshot directories or generated screenshots copied into `docs/`.
  Keep builds, generated reports, recordings, logs, temporary files, operational configuration and
  credentials out of source control.
- Intentional runtime assets, embedded or loaded test fixtures and justified permanent documentation
  illustrations belong in appropriate source directories separate from generated evidence. Link permanent
  illustrations from documentation (for example in `docs/images/`). Preserve all six [branding PNGs](src/SsrsPortal.Mock/Branding)
  byte-for-byte, [SyntheticBranding.cs](src/SsrsPortal.Mock/SyntheticBranding.cs) and the
  [mock project](src/SsrsPortal.Mock/SsrsPortal.Mock.csproj) embedded resource declarations.
- Before committing, inspect `git status --short`, `git diff --stat` and `git diff --cached --stat`.
  Check for unexpected PNG/JPG/JPEG/WebP/GIF images and all excluded material above. Unstage unintended
  additions. Never use `git add -f` except for explicitly justified intentional assets.
  Run `node scripts/check-generated-artifacts.cjs` to check tracked paths including forced additions.
  Keep `docs/*-screenshots/`, `docs/**/screenshots/` and `artifacts/` untracked.

## Independent review and PR closure audits

“Perform a closure audit of PR #NNN”, “Perform a follow-up closure audit of PR #NNN” and “Review PR #NNN
for merge readiness” invoke this entire procedure. Only the PR number is needed. Scale independent review
to risk. A fresh evidence-based assessment in a separate task qualifies without a subagent.

Stay read-only unless explicitly authorized otherwise. Preserve the checkout and isolate temporary probes.
Do not implement fixes, edit tracked files, commit, push, post feedback, change PRs or issues, merge or deploy.

### Establish the candidate and reassess the complete PR

1. Read the PR description, linked issues, requirements, approved decisions, discussion and prior findings.
   Fetch the published head and current target. Record both SHAs, merge base and actual tested revision,
   including merge and tree identities where relevant. Build the acceptance matrix against the approved scope.
2. Inspect every file in the full current diff from the merge base, including tests, documentation,
   configuration, scripts and generated files. Independently trace production behavior, shared callers,
   ownership and failure paths. Check test adequacy, fixture fidelity and lost assertions.
3. Reassess every criterion on every pass, including unchanged portions. On follow-ups verify every previous
   substantive finding, new changes, interactions between fixes and previously passing behavior. Prior
   approval and green CI cannot establish current functional correctness.

### Qualify selectively

Separate functional assessment from execution results. Reuse evidence only while the candidate, scope,
dependencies, environment and assumptions remain applicable. Run missing required checks and repeat
affected checks when implementation, tests or target changes invalidate evidence, a credible concern needs
investigation or repository rules require a fresh run. A follow-up alone warrants no full rerun.
Distinguish fresh results, inspected prior evidence, skips and unverified claims. Never count unavailable,
cancelled, inconclusive, skipped or unperformed checks as passing.

### Classify findings and report one verdict

Block substantive approved requirement failures and material introduced or worsened regressions.
Base severity on demonstrated behavior, impact and actual risk. Separate nonblocking defects, unrelated
pre-existing defects, accepted limitations and optional improvements. Style preferences, hypothetical
improvements and unrelated debt alone cannot block closure. Escalate material data integrity, authorization,
report confidentiality, delivery, recovery, deployment or operational safety concerns for an explicit
maintainer decision.

For each substantive finding give severity, location, expected and actual behavior, evidence, impact,
established root cause and smallest credible correction. Compare with the integration baseline when needed
for attribution. Reproduce where practical. Conclusive source evidence can suffice.

Immediately before the verdict, recheck remote head and target. Reconcile any changes affecting conclusions
or evidence. Report reviewed identities, acceptance matrix, independent conclusions, qualification results,
classified findings, limitations and outstanding acceptance. Give one verdict using all nine assessments.

| Assessment | Ratings |
| --- | --- |
| Functional approval | GRANTED / WITHHELD |
| Hosted qualification | PASS / FAIL / NOT REQUIRED / UNVERIFIED |
| .NET qualification | PASS / FAIL / NOT REQUIRED / UNVERIFIED |
| Browser qualification | PASS / FAIL / NOT REQUIRED / UNVERIFIED |
| SQL Server qualification | PASS / FAIL / NOT REQUIRED / UNVERIFIED |
| Windows and packaging qualification | PASS / FAIL / NOT REQUIRED / UNVERIFIED |
| Manual accessibility qualification | PASS / FAIL / NOT REQUIRED / PENDING |
| Live integration acceptance | PASS / FAIL / NOT REQUIRED / PENDING |
| Merge readiness | READY / NOT READY |

Use PASS for verified success, FAIL for failure and NOT REQUIRED only when inapplicable under scope
and repository rules. Use UNVERIFIED for missing evidence or PENDING for outstanding manual or live
acceptance. Grant functional approval only when evidence
establishes the approved contract and no substantive functional blocker remains. Declare READY only with
functional approval and passing mandatory pre-merge qualifications. Otherwise report NOT READY. Identify
post-merge or pre-deployment acceptance separately. Manual and live checks are scope-dependent.
Once ready, stop. Avoid extra cycles for speculative risks, optional coverage or unchanged conclusions.

When substantive corrections are required, unless instructed otherwise, provide one self-contained Codex
task in a single uninterrupted fenced `text` block. Identify the repository and PR, cover all substantive
findings and shared causes, preserve the approved contract and specify regression tests and verification.
Direct the implementer to commit and push on the existing branch without renaming it, update the same PR
and leave it open and unmerged. Omit the task when no correction is needed.
