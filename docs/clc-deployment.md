# SSRS Web Deployment and Commissioning Guide

Commission DEV first, then repeat the procedure on the dedicated Production server. Each host has its own runner, configuration, permissions and deployment state. The runner service uses a deployment account with an enabled local Administrators token. A separate, least-privilege, nonadministrator AD service account is recommended for the IIS pool.

Provision application settings and persistent data, initialize a fresh host or adopt existing IIS resources, and run read-only **Validate**. Push an authorized release tag and verify the workflow and application. For the existing DEVWEB pilot, start with the [fresh-state handoff](#devweb-fresh-state-handoff).

SSRS Web uses Clc.Deployment `v0.1.0-beta.20` and `Clc.Deployment.AspNetCore` `0.1.0-beta.20`. Fresh commissioning provisions stopped IIS resources, recommended runtime ACLs and optional HTTPS bindings. Existing-host adoption creates fresh deployment records using the administrator-managed site and pool. [Toolkit release](https://github.com/clcdpc/clc-deployment/releases/tag/v0.1.0-beta.20) · [NuGet companion](https://www.nuget.org/packages/Clc.Deployment.AspNetCore/0.1.0-beta.20)

## 1. Verify GitHub configuration

Use repository administrator access in `clcdpc/ssrs-web`. Use the actual Windows hostname as the GitHub runner name.

| Target | Target ID, GitHub environment and runner label | `CLC_RUNTIME_ACCOUNT` |
| --- | --- | --- |
| DEV | `ssrs-web-dev` | `clcdpc\ssrs-web` |
| Production | `ssrs-web-production` | `clcdpc\ssrs-web` |

1. Under **Settings → Rules → Rulesets**, verify that active rules for `master` require a pull request, block force pushes and protect the branch from deletion.
2. Check that `mock` and `windows-deployment-compatibility` are required status checks and **Required approvals** is `0`. [GitHub ruleset reference](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets)
3. Verify the active tag creation ruleset for `v*` restricts creation to authorized release actors.
4. Verify the separate `v*` tag protection ruleset blocks updates and deletion, including for actors permitted to create version tags.
5. Under **Settings → General → Releases**, verify **Enable release immutability** is selected. [GitHub release immutability settings](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes)
6. Under **Settings → Environments**, open or create the two target environments and verify these settings for each. [GitHub environment settings](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)

   - **Deployment branches and tags** is **No restriction**.
   - **Required reviewers** and **Wait timer** are unset.

7. Under **Environment variables** in each target, set the required nonblank `CLC_RUNTIME_ACCOUNT`. Optionally set `CLC_HTTPS_BINDINGS` using that server's approved bindings and installed certificates. [GitHub configuration variables](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/use-variables#creating-configuration-variables-for-an-environment) · [HTTPS binding input](#https-binding-input)
8. Remove every repository and organization definition of both variables, including empty definitions. Hosted admission blocks all three operations when either broader value resolves to a nonempty string, including whitespace, even with a dispatch binding override. GitHub applies scope precedence, so an empty repository definition can mask an organization definition. Successful admission confirms only that the job saw no nonempty resolved values. Verify removal in both broader scopes independently. [GitHub variable precedence](https://docs.github.com/en/actions/reference/workflows-and-actions/variables#configuration-variable-precedence)

Preview, Initialize and Validate require a protected `master` dispatch and share the target environment and queue with tagged deployment. Commissioning uses `deployment: false`. Find its evidence in the workflow summary, host operation log and protected local host records. Tagged releases use normal GitHub deployment tracking and remain unattended. [GitHub deployment tracking](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/deploy-to-environment)

## 2. Prepare the Windows server

Use an elevated x64 Windows PowerShell console on the intended host.

1. Verify that the host runs Windows Server 2022 x64 (build `20348` and `ProductType` `3`).

   ```powershell
   Get-CimInstance -ClassName Win32_OperatingSystem |
       Select-Object Caption, BuildNumber, ProductType, OSArchitecture
   ```

2. Install IIS, IIS Management Scripts and Tools, and the Application Initialization role service (`Web-AppInit`) for the SSRS Web preload and restart settings. Install these prerequisites as a server administrator before commissioning.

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
6. Open a new console and verify that `pwsh` resolves to the approved global installation. Phase 5 confirms resolution in the service job.

   ```powershell
   Get-Command pwsh -CommandType Application | Select-Object -ExpandProperty Source
   ```

7. Confirm outbound HTTPS connectivity on port 443 to the required GitHub Actions destinations through the host's approved network or proxy configuration. [GitHub runner connectivity requirements](https://docs.github.com/en/actions/reference/runners/self-hosted-runners#communication)

## 3. Register or verify the GitHub runner

The approved repository-scoped runner configuration trusts eligible workflows in `clcdpc/ssrs-web`. Their jobs run under the deployment service account with local administrator privileges on the host. This is an accepted operational security tradeoff.

For a fresh installation, confirm there is no matching repository runner or configured local installation. If one exists, use the conditional procedure below.

1. On the Windows server, record the hostname returned by either command.

   ```powershell
   hostname
   # PowerShell alternative
   $env:COMPUTERNAME
   ```

2. In `clcdpc/ssrs-web`, open **Settings → Actions → Runners → New self-hosted runner**. Select **Windows** and **x64**. [GitHub runner registration](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/add-runners#adding-a-self-hosted-runner-to-a-repository)
3. In an elevated PowerShell console, follow GitHub's download, checksum and extraction instructions into the dedicated runner installation directory. After a supported removal, use the existing installation.
4. From that directory, run GitHub's generated `config.cmd` registration command with the repository URL and short-lived token. Use these settings at the prompts.

   - **Scope** is repository `clcdpc/ssrs-web`.
   - **Runner group** is **Default**. Where **Workflow access** is shown, use **All workflows**.
   - **Runner name** is the hostname from step 1, for DEV and Production alike.
   - **Work folder** is `_work`.
   - **Additional label** is the target's runner label from phase 1. GitHub adds `self-hosted`, `Windows` and `X64`.
   - **Run as a service** is **Yes**. Enter the approved deployment account and its password at the service prompts.

Proceed to phase 4 once the service is installed.

### Existing runner only

1. Match the GitHub entry to the local installation. Inspect its `.runner` file for the runner name and repository URL. Check Windows Services for a service pointing into that installation.
2. If the matching service is configured, verify it in phase 4 and continue with that registration. Resolve any repository, hostname or installation mismatch with the infrastructure owner before proceeding.
3. If the matching registration lacks a complete service setup, wait for any job to finish and stop any interactive session for that runner. On the runner's GitHub details page, select **Remove**.
4. From the verified installation directory in an elevated console, run the Windows `config.cmd remove` command shown by GitHub with its removal token. It removes the repository registration, local runner configuration and any service managed by that installation. Keep the extracted runner, `_work` and unrelated files. [GitHub runner removal](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/remove-runners#removing-a-runner-from-a-repository)
5. Return to registration step 2 for a fresh token. Choose Windows service operation during configuration, then verify the service. [GitHub Windows service setup](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/configure-the-application?platform=windows)

## 4. Verify the runner service

1. Open **Services** on the deployment host and locate the GitHub Actions runner service.
2. Confirm **Path to executable** points into the intended runner installation.
3. Confirm **Log On As** is the approved deployment account.
4. Confirm the service is **Running**. Start the matching service if needed.
5. In the repository's **Settings → Actions → Runners**, confirm the runner is online and shows **Idle** when free. [GitHub runner status](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/monitor-and-troubleshoot#checking-the-status-of-a-self-hosted-runner)
6. Compare the registered runner name with the Windows hostname from phase 3.
7. Verify all four labels. Only the intended host should carry its target label. Both host workflows select on `self-hosted`, `Windows`, `X64` and that target label.
8. Verify that the runner service account can run Git and the approved PowerShell from its PATH. The workflow uses Git to verify the consumer and toolkit checkout commits. After installing Git, updating either tool or changing the runner service environment, restart the idle runner service and check resolution again.

   ```powershell
   git --version
   pwsh -NoLogo -NoProfile -NonInteractive -Command 'Get-Process -Id $PID | Select-Object -ExpandProperty Path
       $PSVersionTable.PSVersion.ToString()
       [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture'
   ```

9. For a fresh host, use **Preview** in phase 5 for the runner-service checks. In **Set up job**, match the runner and machine names to the hostname. In **Verify stable PowerShell on the runner**, match the shell path to the approved installation. The toolkit verifies the x64 process and elevated administrator token during host preflight.

## 5. Preview and initialize IIS

For a fresh installation, start with the verified runner online and its ordinary target environment configured. The IIS site and pool both default to `ssrs-web`. Install the approved HTTPS certificates and chain on the server before supplying binding settings.

1. In **Actions**, open **Initialize Deployment Host** and choose **Run workflow**. [Initialization workflow](../.github/workflows/initialize-deployment.yml)
2. Select protected `master` in the branch selector.
3. Select **DEV** or **Production** for the intended host.
4. Select **Preview** and leave **Adopt existing** unchecked for a fresh host.
5. Leave the overrides blank to use the default IIS names and the environment's binding list. Supply `site-name` or `pool-name` independently for a different name. Use `https-bindings` to replace the complete binding list for this dispatch. [HTTPS binding input](#https-binding-input)
6. Run **Preview**.
7. Review the runner identity, toolkit revision, planned permissions and IIS settings, each binding's certificate store and thumbprint, and outstanding administrator actions. Preview is read-only. [Consumer pin](../.clc/release.json)

   - `Preview` reports the plan for the fresh site and stopped pool. Proceed to **Initialize** after reviewing the plan.
   - `AlreadyInitialized` means the inputs match the existing recorded host. Proceed to [Validate](#7-validate-the-deployment-host).
   - `Blocked` or a failed run requires review of the findings and local evidence before proceeding. Preserve any existing IIS resources, files and records while the administrator reconciles the conflict.

8. For a fresh host, run **Initialize** from protected `master` with the same target and any overrides used for Preview. Expect `InitializedNeedsConfiguration`. Matching repeats of Preview and Initialize report `AlreadyInitialized`. Preserve any partial scaffold if initialization fails.
9. Verify the fresh scaffold on the host before adding configuration.

    - The site root points to `Application` in the native ProgramData `clc-ssrs-web` directory and uses the dedicated pool.
    - `Application`, `Config`, `Keys`, `Logs`, `Inbox` and `Deployment` exist as siblings. `Deployment` contains `host.json` and `state.json`. The host record's `siteId` matches the actual IIS site ID.
    - The pool reports `Stopped` with zero workers and both automatic startup flags are disabled. Match any commissioned bindings and certificate selections to the summary. A bound site reports `Stopped`. An unbound site may report `Unknown` or `Unavailable` during fresh initialization. Validation, deployment and recovery require confirmed runtime states.
    - The pool uses `ApplicationPoolIdentity` until an administrator sets the credentials locally. It has No Managed Code, Integrated pipeline, x64, one worker, Load User Profile enabled and overlapping recycling disabled.
    - Review the `ASPNETCORE_ENVIRONMENT=Production` pool setting, site Anonymous Authentication, locked 60-second ANCM shutdown, 90-second pool shutdown, idle timeout zero, AlwaysRunning, preload and Application Initialization. Confirm the planned worker grants took effect.
10. Complete the remaining external prerequisites in [phase 6](#6-configure-the-application-and-iis), then run [Validate](#7-validate-the-deployment-host).

### HTTPS binding input

Set `CLC_HTTPS_BINDINGS` to a JSON array of up to 16 binding objects for the selected target environment. Each object needs an explicit `hostname` and the 40-hex-character `certificateThumbprint` of an existing LocalMachine certificate with a private key and trusted server-authentication chain. Match each hostname to the certificate. Optional fields are `address` (a canonical local IPv4 or IPv6 address, or `*`), `port`, `sni` and `certificateStore`. Defaults are `*`, `443`, `true` and `My`, respectively. Use SNI when names share a listener.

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

Replace the illustrative values with the target's approved local values. An omitted `https-bindings` input uses `CLC_HTTPS_BINDINGS`. A supplied array replaces the whole setting. Supply `[]` to defer bindings even when the variable is set. If both inputs are absent, use the manual binding procedure in phase 6. Keep the same binding selection for Preview and Initialize. [Upstream binding contract](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#host-initialization)

### Existing managed hosts

For a host with current toolkit records, use read-only [Validate](#7-validate-the-deployment-host). For a dedicated existing site and pool with fresh deployment storage, use **Adopt existing** for **Preview** and **Initialize**. Use the same target and IIS names for both runs. Adoption uses the configured runtime account and existing bindings and permissions. Leave the HTTPS override blank and manage IIS settings through the normal administrator procedure. Expect `Preview` followed by `Adopted`. Run **Validate** with adoption unchecked. [Upstream adoption procedure](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#adopt-an-existing-host)

### DEVWEB fresh-state handoff

`v0.1.0-dev.2` published successfully. Attempt `420d3c6a-f481-4786-a756-c49a37068a4f` stopped during application validation before file replacement or IIS activation. DEVWEB has no successful managed receipt. Use the procedure below after the beta.20 adoption lands on protected `master` and the operator authorizes the maintenance window. [Previous workflow run](https://github.com/clcdpc/ssrs-web/actions/runs/48789282843)

1. In GitHub Actions, verify that no release, commissioning or recovery operation for `ssrs-web-dev` is running or queued. Verify on DEVWEB that no manual operation holds the target lock. Keep the maintenance window exclusive through Validate.
2. Inspect `C:\ProgramData\clc-ssrs-web\Application`, including hidden entries. Confirm it is empty or intact in the expected pre-installation state. Investigate any unexpected files before proceeding.
3. In elevated PowerShell on DEVWEB, move the obsolete records to an administrator-controlled sibling directory outside the managed root. Preserve `Config`, `Keys`, `Logs`, `Inbox` and all other persistent data. Keep the existing IIS site and pool `ssrs-web`, the `clcdpc\ssrs-web` identity and credentials, bindings, certificates, ownership and permissions.

   ```powershell
   $records = 'C:\ProgramData\clc-ssrs-web\Deployment'
   $archive = 'C:\ProgramData\clc-ssrs-web.Deployment-dev.2-420d3c6a'
   if (Test-Path -LiteralPath $archive) { throw 'Choose an unused administrator-controlled archive path.' }
   Move-Item -LiteralPath $records -Destination $archive -ErrorAction Stop
   ```

4. Edit the authoritative `C:\ProgramData\clc-ssrs-web\Config\application.json` in place. Set `Portal.Diagnostics.ShowDetailsInBrowser` to `false`. DEVWEB uses the `Production` ASP.NET Core environment. Keep the remaining operational settings and file permissions.
5. Open **Actions → Initialize Deployment Host → Run workflow**. Select branch **master**, target **DEV**, operation **Preview**, and check **Adopt existing**. Leave the site, pool and HTTPS overrides blank. If Preview reports `Blocked`, open the **Run the pinned host operation** step log for the detailed findings. The log reports when files left in `Deployment` prevent adoption. Review the successful plan before dispatching the next operation.
6. Dispatch **Initialize** with the same branch, target and **Adopt existing** setting. Verify the job reports `Adopted` and creates fresh `host.json` and `state.json`. The ordinary `ssrs-web-dev` environment supplies `CLC_RUNTIME_ACCOUNT` and the runner label.
7. Dispatch **Validate** for **DEV** on **master** with **Adopt existing** unchecked and all overrides blank. Resolve findings and obtain `ReadyForFirstDeployment` before the release.

   These commands are the equivalent dispatches. Wait for each run and review its result before sending the next command.

   ```powershell
   gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=DEV -f operation=Preview -f adopt-existing=true
   gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=DEV -f operation=Initialize -f adopt-existing=true
   gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=DEV -f operation=Validate -f adopt-existing=false
   ```

   For direct execution, use elevated stable x64 PowerShell on DEVWEB and import `Clc.Deployment.psd1` from the verified beta.20 distribution. Run the same sequence and review each result before continuing. [Toolkit installation](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/installation.md)

   ```powershell
   $hostInputs = @{
       ApplicationId = 'ssrs-web'
       TargetId = 'ssrs-web-dev'
       ExpectedRuntimeAccount = 'clcdpc\ssrs-web'
       RuntimeEnvironment = 'Production'
   }
   Initialize-ClcDeploymentHost -Operation Preview @hostInputs -AdoptExisting
   Initialize-ClcDeploymentHost -Operation Initialize @hostInputs -AdoptExisting
   Test-ClcDeploymentHost @hostInputs
   ```

8. After successful Validate and explicit release authorization, follow [the tag procedure](#8-preflight-and-deploy-an-authorized-release) for `v0.1.0-dev.3` at the reviewed beta.20 consumer commit. The tag was unused at adoption. Check the exact ref again immediately before creation. Preserve both earlier DEV tags and the published `v0.1.0-dev.2` release.

**NOT RUN** for this adoption. Live DEVWEB fresh-state reset, live DEVWEB commissioning and validation, first managed DEV deployment, and Production deployment and acceptance.

## 6. Configure the application and IIS

Keep the site and pool stopped with both automatic startup flags disabled through first-deployment validation. Complete the remaining actions in the Initialize summary and provision external application dependencies.

### Configure IIS

1. In **IIS Manager → Application Pools**, select `ssrs-web` or the pool name chosen during commissioning. Open **Advanced Settings → Identity → Custom account → Set** and enter the approved `clcdpc\ssrs-web` account and password. The identity must match `CLC_RUNTIME_ACCOUNT`. Initialize already provisions the runtime ACLs. Administrators using direct PowerShell can optionally supply `RuntimeCredential` locally. [Upstream pool identity setup](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#complete-application-provisioning)
2. Verify the account's effective Windows logon right for the configured IIS process model. The default `LogonBatch` requires **Log on as a batch job**. `LogonService` requires **Log on as a service**. Check effective domain Group Policy and applicable deny rights for the account and its groups. Grant only the required right through the approved Windows administration procedure. [IIS process model](https://learn.microsoft.com/en-us/iis/configuration/system.applicationhost/applicationpools/add/processmodel)
3. If bindings were deferred, configure one or more HTTPS bindings with explicit portal DNS hostnames and ports. Use SNI for names sharing an address and port and a current, trusted hostname-matching Local Computer certificate with a private key for each binding. Confirm the site reports `Stopped` after binding. Configure DNS and maintain the certificates and their intermediates for all intended clients. The Windows hostname identifies the GitHub runner. IIS supplies the portal hostnames.
4. Verify the intended `Production` runtime settings, site Anonymous Authentication and applicable ANCM and pool policies. Use approved maintenance for any required changes to an existing host. Retain one-worker in-process hosting and keep detailed errors, routine stdout logging, request/body tracing and query logging disabled. [IIS hosting settings](operations/README.md#host-setup)
5. Inspect the effective site-level IIS request limits and align the portal's report link byte limits. After deployment, verify boundary-sized clipboard and subscription links through the public HTTPS endpoint. [Report link hosting and live checks](operations/README.md#report-link-hosting)

### Prepare storage and permissions

1. Resolve the application root on the server using the native ProgramData known folder. Keep this variable for configuration provisioning.

   ```powershell
   $appDataDirectory = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'clc-ssrs-web'
   $appDataDirectory
   ```

2. Inspect ownership and inheritance in **Security → Advanced**. Confirm the commissioned worker access and administrative control of protected paths. Use the manual permissions procedure for an existing host or exceptional provisioning that needs correction. [NTFS permission reference](operations/README.md#post-initialization-ntfs-permissions)

### Provision external application configuration

Provision the file before deploying the managed application.

1. Obtain `src/SsrsPortal/application.Example.json` from a checkout of the approved source revision for the intended release, or save the raw file from that commit in GitHub. [Configuration example](../src/SsrsPortal/application.Example.json)
2. For a fresh installation, create `Config\application.json` in the initialized application root. Supply the absolute path to the example. The copy fails if the destination exists. [External configuration provisioning](operations/README.md#external-configuration-provisioning)

   ```powershell
   $reviewedExample = Read-Host 'Enter the absolute path to the reviewed application.Example.json'
   $configFile = Join-Path $appDataDirectory 'Config\application.json'
   [IO.File]::Copy($reviewedExample, $configFile, $false)
   ```

   **Existing configuration only.** Skip the copy and review the file in place. Before validation or deployment, remove `MaxFileSizeBytes`, `MaxArchiveFiles` and `Rotation` from `Logging:File`. Keep `Enabled` and `RetentionDays` or omit the section for defaults. Update collectors to read `Logs/yyyy-MM-dd.log`. [Logging reference](operations/troubleshooting.md#persistent-file-logging)

3. Restrict the file to administrative control and worker read access before entering credentials. Store secrets in the protected external file. Keep them out of command lines, GitHub variables, source control and the managed `Application` directory.
4. Set `AllowedHosts` to the approved portal hostname or hostnames. Include each IIS hostname intended to serve this portal.
5. Configure the SSRS endpoint and catalog. [SSRS access and catalog policy](operations/README.md#shared-catalog-policy)

   - Set `Portal:ReportServer` to the approved HTTPS `/ReportServer` endpoint.
   - Set `Portal:ReportAccessPolicy` to `GlobalBlocklist` and enter `AllowedRoots` and `ExcludedPrefixes`.
   - Keep `Portal:UseMock` and `Portal:TestAuth` false.
   - Confirm the actual worker account has view and execute permissions on the approved catalog and its dependencies.

6. Configure the approved organizational multi-tenant Entra registration. [Entra registration and assignment](operations/README.md#registration-and-assignment)

   - For every hostname intended for Entra sign-in, register its HTTPS origin plus `/signin-oidc` as a Web redirect URI. Include the portal port if nondefault.
   - Confirm tenant consent and assignment of the exact `ReportViewer` role.
   - Set `Entra:ClientId`, `Entra:ClientSecret` and the approved organizational GUIDs in `Entra:AllowedTenantIds`.

7. Confirm outbound HTTPS access to Entra and SSRS from the IIS host.
8. Provision the conventional `Keys` directory and verify `LoadUserProfile=true` and `setProfileEnvironment=true` on the IIS pool. Keep the worker profile and existing key files. The application verifies user-scope DPAPI and uses `DataProtection:KeyRingPath` when an explicit external path is configured. [Persistent Data Protection keys](operations/README.md#persistent-data-protection-keys)
9. Set `Portal:Diagnostics:ShowDetailsInBrowser` to `false` for IIS. Confirm `Logging:File:Enabled` is `true` and replace the remaining `REPLACE_ME` settings with their approved values. The worker verifies log writes at startup. [Configuration reference](operations/README.md#configuration-reference) · [Persistent file logging](operations/troubleshooting.md#persistent-file-logging)
10. Recheck effective permissions on `Config` and `application.json`. The worker needs read access and administrators retain write control. [Configuration protections](operations/README.md#protecting-and-changing-configuration)

### Optional services

Leave `CatalogMonitor:Enabled` and `Subscriptions:Enabled` false until their prerequisites are provisioned and verified. The portal can serve reports with both disabled.

- For SQL catalog monitoring, verify the SSRS schema, TLS and read-only grants before enabling it. [SQL catalog monitor](operations/catalog-monitor.md)
- For subscriptions, use the approved administrative setup artifact from the reviewed source. Provision the database, roles and Postmark settings and verify the subscription-ready IIS settings. Keep a new site and pool stopped with automatic startup disabled. Verify Hangfire and actual delivery after startup. [Deployed-host subscription provisioning](operations/subscriptions.md#deployed-host-subscription-provisioning)

## 7. Validate the deployment host

1. Open **Initialize Deployment Host → Run workflow** and select protected `master`.
2. Select the same target used for initialization.
3. Select **Validate**.
4. Leave **Adopt existing** unchecked and the overrides blank. Validate reads the recorded site and pool and uses `CLC_RUNTIME_ACCOUNT` from the selected target environment.
5. Run the workflow.
6. Review the summary. For a first deployment, expect `ReadyForFirstDeployment` with the site and pool stopped. A previously deployed host that passes returns `ReadyForDeployment`. Both results describe the predeployment checks below.
7. Resolve findings and repeat **Validate**. If it reports a pending cutover, use the [explicit recovery procedure](operations/troubleshooting.md#deployment-failure-and-explicit-recovery).

Validate is read-only. It checks the configured IIS resources, runtime identity, local HTTPS prerequisites, external configuration file, deployment state and the deployment account's access to the `Deployment` directory. A clear runtime environment mismatch is reported when IIS can determine it. The released application verifies its actual environment and dependencies at startup. [Toolkit host checks](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#iis-hosting-checks)

Managed IIS startup exercises the actual worker's credentials and permissions. Deployment validates application configuration and requires exact application readiness, including the application's startup checks for Data Protection and logging. Verify Entra sign-in, SSRS execution and any enabled SQL or delivery services during live acceptance. [Live acceptance checklist](#9-verify-live-application-acceptance)

## 8. Preflight and deploy an authorized release

Before an authorized release actor pushes a tag, confirm:

- The intended release environment has the required settings and `CLC_RUNTIME_ACCOUNT`. Its runner is online with the correct target label.
- Host **Validate** passed and the required external configuration is provisioned.
- The exact intended source commit contains the expected tagged release workflow and consumer configuration. The intended version tag is unused locally and remotely.

Use the version format for the target you validated. If the host has a successful receipt, choose a higher version for an upgrade. The version components range from 0 to 9999 and prerelease ordinals range from 1 to 9998, without leading zeroes.

- `vMAJOR.MINOR.PATCH-dev.N` deploys to DEV. Authorized DEV tags may select unmerged commits.
- `vMAJOR.MINOR.PATCH` deploys to Production and requires protected `master` ancestry.
- `vMAJOR.MINOR.PATCH-beta.N` and `vMAJOR.MINOR.PATCH-rc.N` publish artifacts only.

1. In a clone with `origin` pointing to `clcdpc/ssrs-web` for fetch and push, select the target that passed host validation and enter the full SHA of the reviewed commit. Use the same PowerShell session through step 6 and stop on any error.

   ```powershell
   $target = Read-Host 'Enter the validated target (DEV or Production)'
   switch -CaseSensitive ($target) {
       'DEV' { git fetch --no-tags origin }
       'Production' { git fetch --no-tags origin refs/heads/master:refs/remotes/origin/master }
       default { throw 'Enter DEV or Production.' }
   }
   if ($LASTEXITCODE -ne 0) { throw 'Could not fetch the release source from origin.' }

   $sourceCommit = Read-Host 'Enter the full reviewed source commit SHA'
   $resolvedCommit = git rev-parse --verify --end-of-options "$sourceCommit^{commit}"
   if ($LASTEXITCODE -ne 0 -or $resolvedCommit -cne $sourceCommit) {
       throw 'Enter the full SHA of an available commit.'
   }
   ```

   If the approved DEV commit is missing after the fetch, fetch a branch (`refs/heads/<branch>`) or pull request head (`refs/pull/<number>/head`) on `origin` that contains it. Then repeat step 1 with the same reviewed SHA. If the commit is only in another clone, have the source owner push it to a branch you can fetch from `origin`.

   ```powershell
   $sourceRef = Read-Host 'Enter the full ref containing the approved DEV commit'
   git fetch --no-tags -- origin $sourceRef
   if ($LASTEXITCODE -ne 0) { throw 'Could not fetch the DEV source ref.' }
   ```

2. Verify the commit and inspect its release workflow and consumer configuration, including the shared revision pin. Stop if either file is missing or the contents differ from the intended release.

   ```powershell
   git show --no-patch --format=fuller $sourceCommit
   if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the source commit.' }

   git show "$($sourceCommit):.github/workflows/release.yml" "$($sourceCommit):.clc/release.json"
   if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the release workflow and consumer configuration.' }
   ```

3. Enter the authorized tag for the selected target. Production checks ancestry against the freshly fetched `origin/master` before prompting for the tag. Use a full clone or deepen a shallow clone if Git lacks the history to verify ancestry.

   ```powershell
   $part = '(?:0|[1-9][0-9]{0,3})'
   $pattern = "\Av$part\.$part\.$part"
   switch -CaseSensitive ($target) {
       'DEV' { $pattern += '-dev\.(?!9999\z)[1-9][0-9]{0,3}' }
       'Production' {
           git merge-base --is-ancestor $sourceCommit refs/remotes/origin/master
           if ($LASTEXITCODE -ne 0) {
               throw 'Could not verify that the source commit is an ancestor of origin/master.'
           }
       }
       default { throw 'Select DEV or Production in step 1.' }
   }

   $tag = Read-Host "Enter the authorized $target tag"
   if ($tag -cnotmatch "$pattern\z") { throw "Invalid $target tag. Use the format and bounds above." }
   ```

4. Check the exact tag ref locally and remotely. Proceed only if both checks succeed and find no matching ref.

   ```powershell
   $tagRef = "refs/tags/$tag"
   $localTag = git for-each-ref --format='%(refname)' $tagRef
   if ($LASTEXITCODE -ne 0 -or $localTag) { throw 'Local tag check failed or the tag exists.' }

   $remoteTag = git ls-remote --refs origin $tagRef
   if ($LASTEXITCODE -ne 0 -or $remoteTag) { throw 'Remote tag check failed or the tag exists.' }
   ```

5. Create the tag at the verified commit.

   ```powershell
   git tag -- $tag $sourceCommit
   if ($LASTEXITCODE -ne 0) { throw 'Could not create the tag.' }
   ```

6. Push only that tag. Keep published tags fixed and use a new authorized version if release bytes must change.

   ```powershell
   git push --no-follow-tags origin "$($tagRef):$tagRef"
   if ($LASTEXITCODE -ne 0) { throw 'Tag push failed. Inspect both refs before retrying.' }
   ```

7. Open the **Release and deploy SSRS Web tag** run in **Actions**. Match its tag and source commit. [Tagged release workflow](../.github/workflows/release.yml)
8. Verify the GitHub-hosted `package` job qualified the application and uploaded its release package.
9. Verify publication succeeded and the GitHub Release for that tag is marked **Immutable**. Record the published `release.zip` SHA-256 digest. [GitHub immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases)
10. Verify the shared deployment ran unattended on the Windows runner named for the intended host and returned `Deployed`. For a failure, preserve the run summary and consult [explicit recovery](operations/troubleshooting.md#deployment-failure-and-explicit-recovery).
11. Confirm the site and pool are **Started**, one worker is running and both automatic startup flags are enabled. The deployment checks exact readiness before enabling startup and again afterward. [Release and toolkit reference](operations/README.md#release-and-toolkit-reference)
12. Review the verified and unsuccessful counts. At each startup check the toolkit probes `/health/ready` on eligible local IIS addresses while keeping the binding's hostname, port, HTTP Host header, TLS SNI and normal certificate validation. Public DNS, proxies, Cloudflare and other servers cannot satisfy this local check. Every binding must pass structural and certificate checks. Deployment requires at least one exact response for this application, release, source commit, runtime environment, with a single worker. Check external access and sign-in for each intended hostname in phase 9. [Toolkit readiness and capacity checks](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/deployment.md#routine-deployment)

    Run Validate after changes to IIS bindings and verify each intended hostname through the usual client route.

### Toolkit operating boundaries

Keep the managed `Application` directory dedicated to SSRS Web and all required persistent state outside it. The overlap check cannot exhaustively resolve unusual UNC forms, including IPv6 or extended UNC representations. Avoid case-only renames of entries with special explicit ACLs. Preservation or restoration of named NTFS alternate data streams is unspecified. [Toolkit host setup](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#prepare-the-host) · [File verification contract](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#release-and-readiness-formats)

## 9. Verify live application acceptance

Record these milestones as they occur:

1. **Host initialized.** Retain the initialization summaries and local IIS and storage observations. For a fresh host, verify Preview left IIS and storage untouched, then confirm both records and the scaffold checks from phase 5.
2. **Host validated.** Retain the `ReadyForFirstDeployment` or `ReadyForDeployment` summary and the evidence for runtime permissions, bindings and the expected IIS state.
3. **First deployment successful.** Retain the successful receipt, release digest, IIS startup and exact HTTPS readiness result from phase 8.
4. **Live application acceptance completed.** Record the evidence for each applicable check below.

- From the deployment host, verify anonymous HTTPS `/health/ready` on every intended production hostname and port. Match the release ID, source commit and `Production` environment. Exercise sign-in on each intended OIDC origin.
- Confirm the effective AD worker identity, Entra sign-in and authorization, SSRS catalog access and report execution with the actual IIS topology. Verify render and export fidelity, accessibility, isolation and known-record date boundaries. [Application live gates](operations/README.md#live-gate-checklist)
- Confirm the worker can use the persistent DPAPI ring across recycle and verify the actual file logging and rollover behavior. [Persistent keys](operations/README.md#persistent-data-protection-keys) · [Live IIS and logging checks](operations/troubleshooting.md#live-iis-acceptance)
- Deploy a newer authorized release in DEV. Verify the retained prior Application backup and preservation of external Config, Keys and Logs under the same worker profile.
- Exercise failed deployment and explicit recovery under the controlled DEV conditions below.
- Where enabled, complete the live [SQL catalog monitor](operations/catalog-monitor.md) and [subscription and delivery](operations/subscriptions.md#rollback-and-dev-acceptance) checks.

### Controlled DEV recovery acceptance

Use an approved DEV acceptance window on an already commissioned DEV host with a known-good prior release. Confirm the test can be isolated from staff traffic, scheduled work and other deployments. Leave the recovery check open if that isolation is unavailable.

1. Run the approved readiness-failure scenario within the reserved window. Preserve the failed attempt ID, local evidence and observed IIS state.
2. Verify the retained backup for the prior release.
3. Confirm read-only **Validate** reports a pending cutover. Preserve the state and original attempt until recovery completes.
4. Resolve the test-induced failure before restoring the prior release. Use the failed attempt ID and a nonsecret reason. [Explicit recovery procedure](operations/troubleshooting.md#deployment-failure-and-explicit-recovery)
5. Verify the recovered managed files, IIS startup state and exact readiness for the prior release. Retain the original attempt evidence.
