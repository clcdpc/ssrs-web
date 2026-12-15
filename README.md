# SSRS staff report portal

A .NET 10 Razor Pages portal for browsing SSRS reports, entering parameters, viewing sanitized HTML, and downloading PDF, XLSX, DOCX, or CSV.

Staff in approved Microsoft Entra tenants need the `ReportViewer` role. Everyone shares the catalog defined by `AllowedRoots` and `ExcludedPrefixes`. SSRS uses the Windows process/IIS service-account identity, not the signed-in user's identity. SSRS controls report definitions, dependencies, credentials, and execution.

Optional [subscriptions](docs/operations/subscriptions.md) use SQL Server, Hangfire, and Postmark without archiving output. The optional read-only [SQL monitor](docs/operations/catalog-monitor.md) triggers catalog refreshes. It never grants access.

## Documentation

| Task | Start here |
| --- | --- |
| Prepare a target | [GitHub and Windows prerequisites](docs/clc-deployment.md#1-verify-github-configuration) · [Fresh IIS](docs/clc-deployment.md#5-preview-and-initialize-iis) · [Adopt existing IIS](docs/clc-deployment.md#existing-managed-hosts) |
| Configure the portal | [First configuration](docs/clc-deployment.md#6-configure-the-application-and-iis) · [Change settings](docs/operations/README.md#protecting-and-changing-configuration) · [Staff access](docs/operations/README.md#registration-and-assignment) |
| Release | [Validate a target](docs/operations/releases.md#validate-the-host) · [Deploy DEV or Production](docs/operations/releases.md) · [Verify success](docs/operations/releases.md#verify-the-release) |
| Resolve an incident | [Diagnose symptoms](docs/operations/troubleshooting.md) · [Retry, restore or repair](docs/operations/troubleshooting.md#deployment-failure-and-explicit-recovery) |
| Look up a setting or contract | [Operations reference](docs/operations/README.md) · [Release and IIS lifecycle](docs/behavior/deployment.md) · [Delivery](docs/behavior/subscriptions.md) |
| Develop and test | [Local DEV SSRS](#run-locally-against-dev-ssrs) · [Synthetic checks](#verification) · [Packaging, CI and SQL](docs/verification.md) · [Live acceptance](#live-acceptance) |
| Understand report behavior | [Catalog and workspace](docs/behavior/report-workspace.md) · [Expand/collapse](docs/behavior/report-expand-collapse.md) · [Branding](docs/behavior/ssrs-branding.md) · [SOAP fixtures](tests/SsrsPortal.Tests/Fixtures/README.md) |

## Run locally against DEV SSRS

Use a Windows development machine with the [repository SDK](global.json) and approved DEV access. The local build runs in `Development` under your Windows identity. Use the [synthetic checks](#verification) if you don't have live access.

1. From the repository root, restore with `dotnet restore SsrsPortal.slnx --locked-mode` and trust the local HTTPS certificate with `dotnet dev-certs https --trust`.
2. Locate `clc-ssrs-web\Config\application.json` under native ProgramData. Preserve an existing file. If absent, run the command below once and expect setup instructions and a stop after starter creation. Arrange [protected access](docs/operations/README.md#protecting-and-changing-configuration) before entering secrets.
3. Set `AllowedHosts` for `localhost`. Replace all `REPLACE_ME` values, including the HTTPS DEV `/ReportServer` endpoint, catalog roots, Entra client ID, secret and allowed tenant GUIDs. Review exclusions under `GlobalBlocklist`. Keep `Portal:UseMock` and `Portal:TestAuth` false. Grant the process identity the approved [SSRS access](docs/operations/README.md#shared-catalog-policy).
4. Register `https://localhost:7443/signin-oidc` as a Web redirect URI and obtain the exact [ReportViewer role](docs/operations/README.md#registration-and-assignment). Start or restart from the repository root.

```powershell
dotnet run --project src/SsrsPortal --no-launch-profile -- --environment Development --urls https://localhost:7443
```

Open [the local portal](https://localhost:7443), sign in and check the expected catalog. Invalid settings stop startup. Restart after edits. Reserve mock authentication and temporary configuration overrides for isolated Development tests. Leave subscriptions disabled unless you have completed [local subscription setup](docs/operations/subscriptions.md#local-development-initialization).

## Verification

Install the SDK in [global.json](global.json), PowerShell 7+, and Node.js 24 (the CI version). Run from the repository root in PowerShell. Stop on a failed command.

```powershell
dotnet restore SsrsPortal.slnx --locked-mode
dotnet build SsrsPortal.slnx -c Release --no-restore
dotnet test SsrsPortal.slnx -c Release --no-build
pwsh -NoProfile -File ./scripts/Test-ConfigurationPublishGuard.ps1
npm ci
npx --no-install playwright install chromium
pwsh -NoProfile -File ./scripts/Test-Portal.ps1
```

The browser runner starts an isolated synthetic portal with temporary configuration and an available HTTPS port, then cleans up. It never uses ProgramData configuration or live Entra/SSRS services. On Linux, install the required libraries and fonts with `npx --no-install playwright install --with-deps chromium` before starting the browser runner.

Use `-Port` or `-BrowserExecutable` to override the runner defaults. The runner prefers an explicit executable, then `PORTAL_BROWSER_EXECUTABLE`, then Windows Edge when available, then Playwright Chromium. Pass `-BrowserExecutable ''` to select managed Chromium on Windows. For an already running synthetic portal, use `npm run test:browser`; `PORTAL_BASE_URL` defaults to `https://localhost:7443`.

Continue with [packaging, dependency and repository checks](docs/verification.md), including the additional browser suites and Windows compatibility checks. Keep generated evidence under ignored `artifacts/`.

## Tagged releases

[Commission each host](docs/clc-deployment.md) from protected `master`. Both run in `Production`. [Authorized tags](docs/operations/releases.md) trigger hosted qualification and immutable publication. DEV tags may deploy unmerged changes. Stable tags deploy only from protected `master` history. Deployment is tracked and unattended. Beta and RC only publish.

## Live acceptance

Synthetic tests do not prove live IIS/Entra/AD, SSRS/SQL, delivery, export fidelity, accessibility, or load behavior. Missing Windows/local-SQL prerequisites mean skipped or inconclusive tests, not passes. Complete the [live gates](docs/live-acceptance.md), including report streams and cancellation/isolation. [Known-record date boundaries](docs/date-parameter-boundary-acceptance.md) remain open. The revised SQL monitor query has not run against DEV; the SSRS product build remains unverified.

## Contributing

Branch from `master` and open a PR against it. Follow [repository guidance](AGENTS.md); do not merge without authorization. Browser checks live in `tests/browser/`, release tools in `scripts/release/`, and SQL/provisioning tools in `scripts/subscriptions/`.

## License

Central Library Consortium owns the project-authored code, licensed under [AGPL-3.0-only](LICENSE). Third-party components retain their own licenses. See [copyright](COPYRIGHT.md), the [binary distribution notice](BINARY-DISTRIBUTION-NOTICE.md), and [licensing guidance](docs/licensing-and-distribution.md).
