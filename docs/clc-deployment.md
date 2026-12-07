# SSRS Web Deployment and Commissioning Guide

Commission DEV first, then repeat the procedure on the dedicated Production server. Each host has its own runner, configuration, permissions and deployment state. Use the approved identities for each host. The runner service uses a deployment account with an enabled local Administrators token. The IIS pool uses a distinct nonadministrator AD service account.

Live beta.14 host validation, deployment and application acceptance remain open. Use the checks in [phase 9](#9-verify-live-application-acceptance) to record the results as you complete them.

Clc.Deployment beta.14 commissions fresh IIS settings, worker permissions and optional credentials and HTTPS bindings. Its native filesystem checks preserve the existing deployment record contracts. [SSRS Web adoption](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/shared-release-orchestration.md#ssrs-web-adoption) · [Toolkit filesystem and host contracts](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/contracts.md#filesystem-policies)

DEVWEB already completed managed initialization with beta.13. After merging the beta.14 integration, configure the DEV commissioning environment and follow the [existing host procedure](#existing-managed-hosts).

## 1. Verify GitHub configuration

Use repository administrator access in `clcdpc/ssrs-web`. Use the actual Windows hostname as the GitHub runner name.

| Target | Target ID, release environment and runner label | Commissioning environment |
| --- | --- | --- |
| DEV | `ssrs-web-dev` | `ssrs-web-dev-commissioning` |
| Production | `ssrs-web-production` | `ssrs-web-production-commissioning` |

1. Under **Settings → Rules → Rulesets**, verify that active rules for `master` require a pull request, block force pushes and protect the branch from deletion.
2. Check that `mock` and `windows-deployment-compatibility` are required status checks and **Required approvals** is `0`. [GitHub ruleset reference](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets)
3. Verify the active tag creation ruleset for `v*` restricts creation to authorized release actors.
4. Verify the separate `v*` tag protection ruleset blocks updates and deletion, including for actors permitted to create version tags.
5. Under **Settings → General → Releases**, verify **Enable release immutability** is selected. [GitHub release immutability settings](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes)
6. Under **Settings → Environments**, open or create both release environments and verify these settings for each. [GitHub environment settings](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments)

   - **Deployment branches and tags** is **No restriction**.
   - **Required reviewers** and **Wait timer** are unset.

7. In **Settings → Environments → New environment**, create `ssrs-web-dev-commissioning` for DEV and `ssrs-web-production-commissioning` when preparing Production. In each commissioning environment under **Deployment branches and tags**, select **Selected branches and tags**. Add exactly one rule of type **Branch** named `master` and leave the allowed tag list empty. Create and protect the environment before any dispatch or credential entry. All three commissioning operations use this policy and still require a protected `master` dispatch. [Upstream commissioning environment setup](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/github-setup.md#commissioning-environments)
8. Under **Environment variables**, set `CLC_RUNTIME_ACCOUNT` to `clcdpc\ssrs-web` in all four environments. The account must match the intended worker for each host. In each commissioning environment, optionally add `CLC_HTTPS_BINDINGS` for that server's approved bindings. [GitHub configuration variables](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/use-variables#creating-configuration-variables-for-an-environment) · [HTTPS binding input](#https-binding-input)
9. For optional credential automation, add `CLC_RUNTIME_PASSWORD` under **Environment secrets** exclusively in the matching protected commissioning environment. The wrapper uses it only for Preview and Initialize, clears the process variable during credential preparation and reports sanitized findings. Use the environment secret as the sole GitHub location for the password. If it was previously stored in an unrestricted release environment, remove it there and rotate it if exposure was possible. [Upstream credential setup](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/github-setup.md#commissioning-environments)

Tagged releases retain their unattended release environment policy. Commissioning and deployment share the queue for the same application and target.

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
8. Check the PowerShell path and version locally. If the installation or machine PATH changed, restart the runner service when idle and recheck resolution in the job.

   ```powershell
   pwsh -NoLogo -NoProfile -NonInteractive -Command 'Get-Process -Id $PID | Select-Object -ExpandProperty Path
       $PSVersionTable.PSVersion.ToString()
       [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture'
   ```

9. For a fresh host, use **Preview** in phase 5 for the runner-service checks. In **Set up job**, match the runner and machine names to the hostname. In **Verify stable PowerShell on the runner**, match the shell path to the approved installation. The toolkit verifies the x64 process and elevated administrator token during host preflight.

## 5. Preview and initialize IIS

For a fresh installation, start with the verified runner online and its protected commissioning environment configured. The IIS site and pool both default to `ssrs-web`. Install the approved HTTPS certificates and chain on the server before supplying binding settings. Verify the worker account and its Batch or Service logon right before using optional credential automation.

1. In **Actions**, open **Initialize Deployment Host** and choose **Run workflow**. [Initialization workflow](../.github/workflows/initialize-deployment.yml)
2. Select protected `master` in the branch selector.
3. Select **DEV** or **Production** for the intended host.
4. Select **Preview**.
5. Leave the overrides blank to use the default IIS names and the environment's binding list. Supply `site-name` or `pool-name` independently for a different name. Use `https-bindings` to replace the complete binding list for this dispatch. [HTTPS binding input](#https-binding-input)
6. Run **Preview**.
7. Review the runner identity, toolkit revision, planned permissions and IIS settings, each binding's certificate store and thumbprint, and outstanding administrator actions. Preview is read-only. Initialize verifies a supplied password with Windows logon. [Consumer pin](../.clc/release.json)

   - `Preview` reports the plan for the fresh site and stopped pool. Proceed to **Initialize** after reviewing the plan.
   - `AlreadyInitialized` means the inputs match the existing recorded host. Proceed with the [existing host procedure](#existing-managed-hosts).
   - `Blocked` or a failed run requires review of the findings and local evidence before proceeding. Preserve any existing IIS resources, files and records while the administrator reconciles the conflict.

8. For a fresh host, run **Initialize** from protected `master` with the same target and any overrides used for Preview. Expect `InitializedNeedsConfiguration`. Matching repeats of Preview and Initialize report `AlreadyInitialized`. Preserve any partial scaffold if initialization fails.
9. Verify the fresh scaffold on the host before adding configuration.

    - The site root points to `Application` in the native ProgramData `clc-ssrs-web` directory and uses the dedicated pool.
    - `Application`, `Config`, `Keys`, `Logs`, `Inbox` and `Deployment` exist as siblings. `Deployment` contains `host.json` and `state.json`. The host record's `siteId` matches the actual IIS site ID.
    - The pool reports `Stopped` with zero workers and both automatic startup flags are disabled. Match any commissioned bindings and certificate selections to the summary. A bound site reports `Stopped`. An unbound site may report `Unknown` or `Unavailable` during fresh initialization. Validation, deployment and recovery require confirmed runtime states.
    - The pool uses the approved account when credentials were supplied. Otherwise it uses `ApplicationPoolIdentity` until an administrator sets the credentials. It has No Managed Code, Integrated pipeline, x64, one worker, Load User Profile enabled and overlapping recycling disabled.
    - Review the `Production` pool environment, site Anonymous Authentication, locked 60-second ANCM shutdown, 90-second pool shutdown, idle timeout zero, AlwaysRunning, preload and Application Initialization. Confirm the planned worker grants took effect.
10. Complete the remaining external prerequisites in [phase 6](#6-configure-the-application-and-iis), then run [Validate](#7-validate-the-deployment-host).

### HTTPS binding input

Set `CLC_HTTPS_BINDINGS` to a JSON array of up to 16 binding objects for the selected commissioning environment. Each object needs an explicit `hostname` and the 40-hex-character `certificateThumbprint` of an existing LocalMachine certificate with a private key and trusted server-authentication chain. Match each hostname to the certificate. Optional fields are `address` (a canonical local IPv4 or IPv6 address, or `*`), `port`, `sni` and `certificateStore`. Defaults are `*`, `443`, `true` and `My`, respectively. Use SNI when names share a listener.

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

Replace the illustrative values with the target's approved local values. An omitted `https-bindings` input uses `CLC_HTTPS_BINDINGS`. A supplied array replaces the whole setting. Supply `[]` to defer bindings even when the variable is set. If both inputs are absent, use the manual binding procedure in phase 6. Keep the same binding selection for Preview and Initialize. [Upstream binding contract](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/contracts.md#fresh-commissioning-options)

### Existing managed hosts

For DEVWEB, create and protect `ssrs-web-dev-commissioning` and set `CLC_RUNTIME_ACCOUNT` as in phase 1. After the integration reaches protected `master`, run read-only Validate with the recorded IIS names.

```powershell
gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=DEV -f operation=Validate
```

Expect `ReadyForFirstDeployment` when there is no current managed release, or `ReadyForDeployment` when there is one. Validate applies the revised permission policy to the existing installation. Preserve IIS settings, runtime credentials, ACLs, `host.json`, `state.json`, the deployment high-water mark, application configuration, keys and the preserved manual installation. A matching Initialize reports `AlreadyInitialized` and preserves these settings. Resolve any actual validation findings or desired lifecycle changes through approved administrator maintenance. After successful validation, follow phases 8 and 9 for the next authorized DEV release and live acceptance. [Upstream existing-host procedure](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/setup-guide.md#existing-managed-hosts)

### Reconcile a failed DEVWEB initialization

This procedure applies only to a failed fresh initialization with both records absent. The historical beta.12 pilot run created `C:\ProgramData\clc-ssrs-web` and the `ssrs-web` IIS site and pool. The site ID was 29, the site had zero bindings, both startup flags were disabled and the pool was stopped. Both deployment records were absent. The prior installation was preserved at `C:\ProgramData\clc-ssrs-web.manual`. Recheck these observations on the host before remediation. [Failed pilot run](https://github.com/clcdpc/ssrs-web/actions/runs/47717331744)

Use the upstream read-only inspection to confirm that both records are still absent and the six directories are empty, administratively owned and free of links or named streams. Verify the site and pool belong to the failed fresh initialization, the site has zero bindings, both startup flags are disabled, and the pool is stopped with zero workers. Check IIS mappings for any unrelated application using the pool or failed namespace. Confirm the `.manual` backup is intact. `Clc.ExistingResources` blocks initialization over a partial scaffold. Preserve the resources until the DEVWEB owner confirms ownership and explicitly authorizes reconciliation. [Upstream failed initialization procedure](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/setup-guide.md#reconcile-a-failed-fresh-initialization)

## 6. Configure the application and IIS

Keep the site and pool stopped with both automatic startup flags disabled through first-deployment validation. Complete the remaining actions in the Initialize summary and provision external application dependencies.

### Configure IIS

1. If `CLC_RUNTIME_PASSWORD` was omitted, set the dedicated pool's approved AD credentials in IIS Manager under **Advanced Settings → Identity → Custom account**. The identity must match `CLC_RUNTIME_ACCOUNT`. The toolkit provisions the runtime ACLs for the specified account whether credentials were supplied or deferred.
2. If bindings were deferred, configure one or more HTTPS bindings with explicit portal DNS hostnames and ports. Use SNI for names sharing an address and port and a current, trusted hostname-matching Local Computer certificate with a private key for each binding. Confirm the site reports `Stopped` after binding. Configure DNS and maintain the certificates and their intermediates for all intended clients. The Windows hostname identifies the GitHub runner. IIS supplies the portal hostnames.
3. Verify the effective pool environment is `Production`, the site has Anonymous Authentication, and the ANCM and pool policies match the commissioning defaults. For an existing host, apply any needed changes through approved maintenance. Retain one-worker in-process hosting and keep detailed errors, routine stdout logging, request/body tracing and query logging disabled. [IIS hosting settings](operations/README.md#host-setup)
4. Inspect the effective site-level IIS request limits and align the portal's report link byte limits. After deployment, verify boundary-sized clipboard and subscription links through the public HTTPS endpoint. [Report link hosting and live checks](operations/README.md#report-link-hosting)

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

   **Existing configuration only.** Skip the copy and review the file in place. Remove the rejected legacy `Logging:File:Rotation` setting, including `"Rotation": "Daily"`. [Logging reference](operations/troubleshooting.md#persistent-file-logging)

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
8. Configure persistent Data Protection. [Persistent Data Protection keys](operations/README.md#persistent-data-protection-keys)

   - Set `DataProtection:KeyRingPath` to the absolute `Keys` directory under the native application root. Escape Windows backslashes in JSON.
   - Set `DataProtection:KeyStoreCompatibilityId` to `ssrs-web-dpapi-user-v1`.
   - Verify `LoadUserProfile=true` and `setProfileEnvironment=true` on the pool for user-scope DPAPI. Preserve the worker profile and any existing key ring across upgrades. The worker creates keys as needed and verifies the ring during startup.

9. Confirm `Logging:File:Enabled` is `true`. The worker verifies its write path in `Logs` at startup. [Persistent file logging](operations/troubleshooting.md#persistent-file-logging)
10. Confirm no `REPLACE_ME` placeholders remain. Set `Deployment.ConfigurationRevision` to a nonsecret revision code before saving. Change the revision on every configuration edit, including secret rotation. [Configuration reference](operations/README.md#configuration-reference)
11. Recheck effective permissions on `Config` and `application.json`. The worker needs read access and administrators retain write control. [Configuration protections](operations/README.md#protecting-and-changing-configuration)

### Optional services

Leave `CatalogMonitor:Enabled` and `Subscriptions:Enabled` false until their prerequisites are provisioned and verified. The portal can serve reports with both disabled.

- For SQL catalog monitoring, verify the SSRS schema, TLS and read-only grants before enabling it. [SQL catalog monitor](operations/catalog-monitor.md)
- For subscriptions, use the approved administrative setup artifact from the reviewed source. Provision the database, roles and Postmark settings and verify the subscription-ready IIS settings. Keep a new site and pool stopped with automatic startup disabled. Verify Hangfire and actual delivery after startup. [Deployed-host subscription provisioning](operations/subscriptions.md#deployed-host-subscription-provisioning)

## 7. Validate the deployment host

1. Open **Initialize Deployment Host → Run workflow** and select protected `master`.
2. Select the same target used for initialization.
3. Select **Validate**.
4. Leave the overrides blank. Validate reads the recorded site and pool and uses `CLC_RUNTIME_ACCOUNT` from the protected commissioning environment. It runs without the runtime password.
5. Run the workflow.
6. Review the summary. For a first deployment, expect `ReadyForFirstDeployment` with the site and pool stopped. A previously deployed host that passes returns `ReadyForDeployment`.
7. Resolve findings and repeat **Validate**. If it reports `RecoveryRequired`, review the pending attempt through the [explicit recovery procedure](operations/troubleshooting.md#deployment-failure-and-explicit-recovery).

Validate is read-only. It checks the recorded site and pool, worker identity, all configured HTTPS bindings and certificates, competing bindings, nonempty external configuration file up to 4 MiB, effective worker and key-store permissions, hosting environment and deployment state. A first-deployment pass requires both startup flags disabled. The deployment later validates application configuration and starts the worker to check Data Protection and logging. Live acceptance covers Entra sign-in, SSRS execution and any enabled SQL or delivery services. [Runtime permissions](operations/troubleshooting.md#startup-troubleshooting-and-deployment)

## 8. Preflight and deploy an authorized release

Before an authorized release actor pushes a tag, confirm:

- The intended release environment has the required settings and `CLC_RUNTIME_ACCOUNT`. Its runner is online with the correct target label.
- Host **Validate** passed and the required external configuration is provisioned.
- The exact intended source commit contains the expected tagged release workflow and consumer configuration. The intended version tag is unused locally and remotely.

Use the version format for the target you validated. For an upgrade, choose a version above the highest one the target has recorded. The version components range from 0 to 9999 and prerelease ordinals range from 1 to 9998, without leading zeroes.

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
12. Review the verified and unsuccessful counts. At each startup check the toolkit probes `/health/ready` on eligible local IIS addresses while keeping the binding's hostname, port, HTTP Host header, TLS SNI and normal certificate validation. Public DNS, proxies, Cloudflare and other servers cannot satisfy this local check. Every binding must pass structural and certificate checks. Deployment requires at least one exact response for this application, release, source commit, runtime environment and configuration revision, with a single worker. Check external access and sign-in for each intended hostname in phase 9. [Toolkit readiness and capacity checks](https://github.com/clcdpc/clc-deployment/blob/0c195d9a85ffd37346e10fb7baf5e8fc560d956b/docs/deployment.md#routine-deployment)

    Administrators can add or remove aliases between attempts. Validate the new configuration before the next release. Existing v1 host records keep their original identity and historical URL. Older tagged workflows retain their old toolkit and single-binding requirements.

## 9. Verify live application acceptance

Record these milestones as they occur:

1. **Host initialized.** Retain the initialization summaries and local IIS and storage observations. For a fresh host, verify Preview left IIS and storage untouched, then confirm both records and the scaffold checks from phase 5.
2. **Host validated.** Retain the `ReadyForFirstDeployment` or `ReadyForDeployment` summary and the evidence for runtime permissions, bindings and the expected IIS state.
3. **First deployment successful.** Retain the release digest, attempt ID, actual IIS startup and exact HTTPS readiness result from phase 8.
4. **Live application acceptance completed.** Record the evidence for each applicable check below.

- From the deployment host, verify anonymous HTTPS `/health/ready` on every intended production hostname and port. Match the release ID, source commit, `Production` environment and configuration revision. Exercise sign-in on each intended OIDC origin.
- Confirm the effective AD worker identity, Entra sign-in and authorization, SSRS catalog access and report execution with the actual IIS topology. Verify render and export fidelity, accessibility, isolation and known-record date boundaries. [Application live gates](operations/README.md#live-gate-checklist)
- Confirm the worker can use the persistent DPAPI ring across recycle and verify the actual file logging and rollover behavior. [Persistent keys](operations/README.md#persistent-data-protection-keys) · [Live IIS and logging checks](operations/troubleshooting.md#live-iis-acceptance)
- Deploy a newer authorized release in DEV. Verify the retained prior Application backup and preservation of external Config, Keys and Logs under the same worker profile.
- Exercise failed deployment and explicit recovery under the controlled DEV conditions below.
- Where enabled, complete the live [SQL catalog monitor](operations/catalog-monitor.md) and [subscription and delivery](operations/subscriptions.md#rollback-and-dev-acceptance) checks.

### Controlled DEV recovery acceptance

Use an approved DEV acceptance window on an already commissioned DEV host with a known-good prior release. Confirm the test can be isolated from staff traffic, scheduled work and other deployments. Leave the recovery check open if that isolation is unavailable.

1. Run the approved readiness-failure scenario within the reserved window. Preserve the failed attempt ID, local evidence and observed IIS state.
2. Verify the retained backup for the prior release.
3. Confirm read-only **Validate** reports `RecoveryRequired`. The pending attempt blocks ordinary deployment.
4. Resolve the test-induced failure before restoring the prior release. Use the failed attempt ID and a nonsecret reason. [Explicit recovery procedure](operations/troubleshooting.md#deployment-failure-and-explicit-recovery)
5. Verify the recovered managed files, IIS startup state and exact readiness for the prior release. Retain the original attempt evidence.
