# SSRS Web Deployment and Commissioning Guide

| Host state | Where to start |
| --- | --- |
| New dedicated server | Prepare [GitHub](#1-verify-github-configuration), [Windows](#2-prepare-the-windows-server) and the [runner](#3-register-or-verify-the-github-runner), then [initialize IIS](#5-preview-and-initialize-iis). Start with DEV. Repeat on a separate Production server. |
| Dedicated IIS installation without current records | Verify steps 1–4, then [adopt existing IIS](#existing-managed-hosts). |
| Initialized or adopted | [Configure the application](#6-configure-the-application-and-iis) and [validate](operations/releases.md#validate-the-host). |
| Already commissioned | [Deploy a release](operations/releases.md) or [verify a deployment](operations/releases.md#verify-the-release). |
| Failed attempt or uncertain records | Stop and [inspect deployment state](operations/troubleshooting.md#deployment-failure-and-explicit-recovery). Never initialize over an incident. |

Arrange repository administration and elevated Windows access. Use a dedicated deployment account and a separate least-privilege, nonadministrator AD account for IIS. Keep passwords and operational files off GitHub.

## 1. Verify GitHub configuration

In **clcdpc/ssrs-web → Settings**, check live settings against this policy.

1. **Rules → Rulesets** — require PRs to `master` with `mock` and `windows-deployment-compatibility`, zero required approvals, no force pushes or deletion. Restrict `v*` creation to authorized release actors. Use a separate active ruleset to block tag updates and deletion even for creators.
2. **General → Releases** — select **Enable release immutability**.
3. **Environments** — create or verify both environments below. Use **No restriction** for deployment branches and tags. Leave required reviewers and wait timers unset.
4. In each environment set `CLC_RUNTIME_ACCOUNT` as shown. For automatic HTTPS setup on a fresh host, set [`CLC_HTTPS_BINDINGS`](operations/README.md#https-binding-input) and install the certificates and chain before Preview. Otherwise configure HTTPS in step 6.
5. Remove both variables from repository **and** organization scope, including empty definitions. Check each scope independently.

| Target | Environment, target ID and runner label | `CLC_RUNTIME_ACCOUNT` |
| --- | --- | --- |
| DEV | `ssrs-web-dev` | `clcdpc\ssrs-web` |
| Production | `ssrs-web-production` | `clcdpc\ssrs-web` |

## 2. Prepare the Windows server

Use elevated x64 Windows PowerShell on the target. Check the build and module version yourself. Reserve `clc-ssrs-web` under native ProgramData on fixed local NTFS. Exclude other IIS roots, including aliases, shares and redirects.

1. Verify that the host runs Windows Server 2022 x64 (build `20348` and `ProductType` `3`).

   ```powershell
   Get-CimInstance -ClassName Win32_OperatingSystem |
       Select-Object Caption, BuildNumber, ProductType, OSArchitecture
   ```

2. Install IIS, IIS Management Scripts and Tools, and the Application Initialization role service (`Web-AppInit`).

   ```powershell
   Install-WindowsFeature -Name Web-Server, Web-Scripting-Tools, Web-AppInit -IncludeManagementTools
   ```

3. Install the x64 .NET 10 Hosting Bundle after IIS. Repair the bundle if it was installed before IIS. [Microsoft Hosting Bundle instructions](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/hosting-bundle?view=aspnetcore-10.0)
4. Verify that the x64 .NET host lists stable `10.0.x` versions of `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App`. Verify IIS registers `AspNetCoreModuleV2` and the DLL at its registered `image` path is x64 with file major version `20`.

   ```powershell
   $dotnet = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'dotnet\dotnet.exe'
   & $dotnet --list-runtimes

   $appCmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
   & $appCmd list config /section:system.webServer/globalModules |
       Select-String -SimpleMatch 'AspNetCoreModuleV2'
   ```

5. Install or verify stable x64 PowerShell `7.6.6` or newer within major version `7`. For a new installation, use the global x64 installer with its PATH option. Keep the installation and machine PATH under administrative control. [Microsoft PowerShell installation instructions](https://learn.microsoft.com/en-us/powershell/scripting/install/install-powershell-on-windows?view=powershell-7.6)
6. Open a new console and verify that `pwsh` resolves to the approved global installation.

   ```powershell
   Get-Command pwsh -CommandType Application | Select-Object -ExpandProperty Source
   ```

7. Install Git for the runner service account. Confirm outbound HTTPS connectivity on port 443 to the required GitHub Actions destinations through the host's approved network or proxy configuration. [GitHub runner connectivity requirements](https://docs.github.com/en/actions/reference/runners/self-hosted-runners#communication)

<a name="existing-runner-only"></a>

## 3. Register or verify the GitHub runner

Eligible workflows run as local administrator. Dedicate one repository-scoped runner to this host. **If a registration or installation exists**, [verify it before continuing](operations/troubleshooting.md#existing-runner-only).

1. Run `hostname` on Windows and record the result. In **Settings → Actions → Runners → New self-hosted runner**, choose **Windows**, **x64**.
2. In elevated PowerShell follow GitHub's [download, checksum and extraction instructions](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/add-runners#adding-a-self-hosted-runner-to-a-repository) in a dedicated directory. Reuse the installation after supported removal.
3. There, run GitHub's generated `config.cmd` with the repository URL and short-lived token. Use **Default** group, **All workflows** where shown, the Windows hostname as name, `_work` and the label from [GitHub configuration](#1-verify-github-configuration). Choose **Run as a service** and enter the deployment account and password locally.

## 4. Verify the runner service

1. In Windows **Services** match the executable path and **Log On As** account. Confirm **Running** and an enabled local Administrators token. Restart the idle service after tool or PATH changes.
2. Under **Actions → Runners**, verify the hostname, **Online** and **Idle** when free. Check labels `self-hosted`, `Windows`, `X64` and the target label. Only this host may carry that target label.
3. Under the service identity verify Git, the approved PowerShell path, version and x64 architecture.

   ```powershell
   git --version
   pwsh -NoLogo -NoProfile -NonInteractive -Command 'Get-Process -Id $PID | Select-Object -ExpandProperty Path
       $PSVersionTable.PSVersion.ToString()
       [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture'
   ```

## 5. Preview and initialize IIS

Complete steps 1–4, then choose one starting point. Keep site and pool stopped with automatic startup disabled through first-deployment validation.

### Fresh installation

Confirm the site, pool and native ProgramData `clc-ssrs-web` root are absent. Leave **Adopt existing** unchecked. Blank overrides use `ssrs-web` for site and pool and the environment's bindings. Set `site-name` or `pool-name` independently if needed. `https-bindings` replaces the whole list. Use `[]` to defer.

[Run Preview and Initialize](#run-preview-and-initialize).

### Existing managed hosts

With current records go directly to [Validate](operations/releases.md#validate-the-host). Preserve DEVWEB's [existing records](behavior/deployment.md#devweb-adoption).

For **first adoption** verify steps 1–4 and reserve exclusive maintenance through validation. Exclude running or queued releases, commissioning, recovery and manual target locks.

1. Confirm the existing dedicated site points to the native `Application` directory. Verify an Integrated x64 pool with one worker and the expected `SpecificUser` account. Inspect all application files, including hidden entries. Preserve the prior site, credentials, bindings, ACLs and persistent data.
2. Require absent or empty `Deployment` storage. If migrating obsolete records, have the administrator establish that they are superseded, preserve the evidence and archive the entire obsolete directory at an unused protected path outside the managed root. Stop if provenance or recovery status is uncertain. [Toolkit adoption](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#adopt-an-existing-host)
3. Check **Adopt existing**. Enter existing names if different from `ssrs-web`. Leave `https-bindings` blank. Use the shared procedure below. [Command equivalents](behavior/deployment.md#adoption-inputs)

### Run Preview and Initialize

1. In **Actions → [Initialize Deployment Host](../.github/workflows/initialize-deployment.yml) → Run workflow**, select protected `master` and the target. Run **Preview** with the inputs above.
2. Expect `Preview` and no IIS or storage changes. Match **Set up job** to the runner and machine names. Check the shell path in **Verify stable PowerShell on the runner** and confirm the [toolkit pin](operations/README.md#release-and-toolkit-reference). Review planned IIS settings, permissions, applicable certificate stores and thumbprints, and remaining administrator actions.
3. Only after `Preview`, run **Initialize** with identical branch, target and overrides. Save both summaries, the host operation log and protected records. Commissioning creates no deployment entry.

| Result | Next action |
| --- | --- |
| `InitializedNeedsConfiguration` | Check fresh resources below. |
| `Adopted` | Confirm new `Deployment\host.json` and `state.json` and unchanged IIS settings, bindings and ACLs. [Review configuration in place](#6-configure-the-application-and-iis). |
| `AlreadyInitialized` on either run | Preserve resources. Complete outstanding [configuration](#6-configure-the-application-and-iis) or [validate](operations/releases.md#validate-the-host). Manage changes separately. |
| `Blocked` or failure on either run | Stop, preserve partial resources and [resolve findings](operations/troubleshooting.md#startup-troubleshooting-and-deployment). |

### Check fresh resources

1. Under native ProgramData `clc-ssrs-web` verify sibling `Application`, `Config`, `Keys`, `Logs`, `Inbox` and `Deployment`. Match `Deployment\host.json` → `siteId` to IIS and confirm `Deployment\state.json` exists.
2. Verify the site points to `Application` and uses the dedicated pool with `ApplicationPoolIdentity`. Require both startup flags off, stopped pool, zero workers and site `Stopped` with approved bindings. Only an unbound site may report `Unknown` or `Unavailable`.

## 6. Configure the application and IIS

Complete the Initialize summary on the intended host as administrator. Keep site and pool stopped with both startup flags disabled through first-deployment validation. Make existing-host changes only in approved maintenance.

### Configure IIS

1. **Fresh** — in **IIS Manager → Application Pools → selected pool → Advanced Settings → Identity → Custom account → Set**, enter `clcdpc\ssrs-web` and its password locally. **Adopted** — verify the existing account without resetting credentials. Match `CLC_RUNTIME_ACCOUNT`. [Pool provisioning](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#complete-application-provisioning)
2. Check effective domain policy and deny rights for the account and its groups. Grant only **Log on as a batch job** for default `LogonBatch` or **Log on as a service** for `LogonService`. [IIS process model](https://learn.microsoft.com/en-us/iis/configuration/system.applicationhost/applicationpools/add/processmodel)
3. Add deferred HTTPS bindings and verify all DNS names and ports. Require current trusted hostname-matching Local Computer certificates with private keys and intermediates. Use SNI for shared listeners. Confirm the bound site is stopped.
4. Check [IIS settings](operations/README.md#host-setup), including `Production`, Anonymous Authentication, one in-process worker, profile loading and logging restrictions. Inspect [effective link limits](operations/README.md#report-link-hosting) before setting portal limits.

<a name="toolkit-operating-boundaries"></a>

### Prepare storage and permissions

In elevated PowerShell locate the root. Keep this session for the copy.

```powershell
$appDataDirectory = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'clc-ssrs-web'
$appDataDirectory
```

Reserve `Application` for replaceable content. Keep persistent state separate, including across aliases, shares and redirects. Never rely on alternate streams. In **Security → Advanced** check ownership, inheritance and [worker grants](operations/README.md#post-initialization-ntfs-permissions). Preserve the worker profile and [key ring](operations/README.md#persistent-data-protection-keys).

### Provision external application configuration

Obtain [application.Example.json](../src/SsrsPortal/application.Example.json) from the reviewed release commit. **Existing file** — skip the copy and [review migrations in place](operations/README.md#protecting-and-changing-configuration). **Missing file** — use the absolute path to the reviewed example. The copy refuses to overwrite.

```powershell
$reviewedExample = Read-Host 'Absolute path to the reviewed application.Example.json'
$configFile = Join-Path $appDataDirectory 'Config\application.json'
[IO.File]::Copy($reviewedExample, $configFile, $false)
```

1. Restrict `Config` and `application.json` to administrators/SYSTEM and worker read access before entering secrets. Keep credentials in this file, off command lines and outside the web root.
2. Set `AllowedHosts` to all approved IIS hostnames separated by semicolons without ports. Verify outbound HTTPS to Entra and SSRS.
3. Set `Portal:ReportServer` to the trusted HTTPS `/ReportServer` endpoint. Set `Portal:ReportAccessPolicy` to `GlobalBlocklist` with approved `AllowedRoots` and `ExcludedPrefixes`. Block aliases separately and verify [worker SSRS permissions](operations/README.md#shared-catalog-policy).
4. [Register Entra and assign ReportViewer](operations/README.md#registration-and-assignment). Register each sign-in origin plus `/signin-oidc`, including nondefault ports. Set `Entra:ClientId`, `Entra:ClientSecret` and `Entra:AllowedTenantIds`.
5. Keep `Portal:UseMock`, `Portal:TestAuth` and `Portal:Diagnostics:ShowDetailsInBrowser` false and `Logging:File:Enabled` true. Replace every `REPLACE_ME`, save and recheck effective permissions. [Settings](operations/README.md#configuration-reference)

### Optional services

Leave `CatalogMonitor:Enabled` and `Subscriptions:Enabled` false unless provisioned. For enabled services complete [SQL monitoring](operations/catalog-monitor.md) or [subscription setup](operations/subscriptions.md#deployed-host-subscription-provisioning) before validation. Defer startup checks until deployment.

## 7. Validate the deployment host

[Run read-only Validate](operations/releases.md#validate-the-host) with adoption unchecked. Save the result. After `ReadyForFirstDeployment` and manual checks, [deploy the first authorized release](operations/releases.md).

<a name="8-preflight-and-deploy-an-authorized-release"></a>
<a name="9-verify-live-application-acceptance"></a>
<a name="controlled-dev-recovery-acceptance"></a>
<a name="devweb-fresh-state-handoff"></a>
<a name="https-binding-input"></a>

[Deploy a release](operations/releases.md) · [Routine verification](operations/releases.md#verify-the-release) · [Live qualification and controlled recovery](live-acceptance.md) · [DEVWEB history](behavior/deployment.md#devweb-adoption) · [Binding format](operations/README.md#https-binding-input)
