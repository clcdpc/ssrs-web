# SSRS Web Deployment and Commissioning Guide

Commission DEV first, then repeat the procedure on the dedicated Production server. Each host has its own runner, configuration, permissions and deployment state. The runner service uses a deployment account with an enabled local Administrators token. A separate, least-privilege, nonadministrator AD service account is recommended for the IIS pool.

DEVWEB completed managed initialization with beta.13 and passed read-only Validate with beta.18. The first managed DEV release, `v0.1.0-dev.1`, passed application qualification, packaging and artifact upload. Publication failed before deployment. Beta.19 Validate, the first successful managed DEV publication and deployment, and live application acceptance remain open. [Failed DEV release](https://github.com/clcdpc/ssrs-web/actions/runs/48710213645) · [Publication diagnosis](operations/troubleshooting.md#release-verification)

SSRS Web uses Clc.Deployment `v0.1.0-beta.19` and the exact `Clc.Deployment.AspNetCore` version `0.1.0-beta.19`. The toolkit preserves the existing deployment record formats. Fresh commissioning sets IIS defaults, provisions recommended runtime ACLs and supports optional HTTPS bindings. An administrator sets the IIS pool credentials locally. [Toolkit release](https://github.com/clcdpc/clc-deployment/releases/tag/v0.1.0-beta.19) · [NuGet companion](https://www.nuget.org/packages/Clc.Deployment.AspNetCore/0.1.0-beta.19) · [Toolkit runtime access policy](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/contracts.md#runtime-access-policy)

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

Preview, Initialize and Validate require a protected `master` dispatch and share the target environment and queue with tagged deployment. Commissioning uses `deployment: false`. Find its evidence in the workflow summary and protected local host records. Tagged releases use normal GitHub deployment tracking and remain unattended. [GitHub deployment tracking](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/deploy-to-environment)

### Migrate beta.14 commissioning

1. Remove any legacy `CLC_RUNTIME_PASSWORD` secrets from GitHub, including any environment, repository and organization locations used for commissioning.
2. Rotate the runtime password if it may have been exposed.
3. Set `CLC_RUNTIME_ACCOUNT` in each ordinary target environment as shown above.
4. Move optional `CLC_HTTPS_BINDINGS` into the corresponding target environment.
5. Remove both variables from repository and organization scope, including empty definitions.
6. Confirm both ordinary environments allow authorized tags to deploy unattended under the repository's release controls.
7. Adopt the pinned workflow, toolkit and companion package together.
8. Run read-only **Preview** for a fresh host or **Validate** for an existing host. Confirm the target in the workflow and confirm deployment history continues to show tagged releases.
9. Retire any existing `ssrs-web-dev-commissioning` or `ssrs-web-production-commissioning` environment once every retained workflow that references it has migrated or been retired. [Upstream migration](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/github-setup.md#migrate-beta14-commissioning)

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
4. Select **Preview**.
5. Leave the overrides blank to use the default IIS names and the environment's binding list. Supply `site-name` or `pool-name` independently for a different name. Use `https-bindings` to replace the complete binding list for this dispatch. [HTTPS binding input](#https-binding-input)
6. Run **Preview**.
7. Review the runner identity, toolkit revision, planned permissions and IIS settings, each binding's certificate store and thumbprint, and outstanding administrator actions. Preview is read-only. [Consumer pin](../.clc/release.json)

   - `Preview` reports the plan for the fresh site and stopped pool. Proceed to **Initialize** after reviewing the plan.
   - `AlreadyInitialized` means the inputs match the existing recorded host. Proceed with the [existing host procedure](#existing-managed-hosts).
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

Replace the illustrative values with the target's approved local values. An omitted `https-bindings` input uses `CLC_HTTPS_BINDINGS`. A supplied array replaces the whole setting. Supply `[]` to defer bindings even when the variable is set. If both inputs are absent, use the manual binding procedure in phase 6. Keep the same binding selection for Preview and Initialize. [Upstream binding contract](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/contracts.md#fresh-commissioning-options)

### Existing managed hosts

After the beta.19 integration PR merges into protected `master`, open **Actions → Initialize Deployment Host → Run workflow**. Select `master`, target **DEV** and operation **Validate**. Leave the site, pool and binding overrides blank. The job selects `ssrs-web-dev` and reads `CLC_RUNTIME_ACCOUNT` from that environment.

```powershell
gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=DEV -f operation=Validate
```

The existing DEVWEB host can proceed directly to read-only **Validate** with the `ssrs-web` IIS site and pool, `clcdpc\ssrs-web` runtime account, `C:\ProgramData\clc-ssrs-web` managed root and `Production` runtime. Preserve the existing records, bindings, environment settings, credentials, ACLs, ownership, configuration, keys and logs. Review the findings and resolve any reported prerequisites before proceeding. DEVWEB must report `ReadyForFirstDeployment`. A previously deployed host reports `ReadyForDeployment` when ready.

Beta.15 **Validate** reported `Clc.DeploymentTrustBoundary` for `C:\ProgramData\clc-ssrs-web\Deployment\host.json` on DEVWEB under its former write-access policy. The beta.16 `Clc.InsufficientRuntimeAccess` finding concerned evaluation of the IIS worker's access to the `Application` directory. [Beta.15 Validate run](https://github.com/clcdpc/ssrs-web/actions/runs/47980705000) · [Beta.16 Validate run](https://github.com/clcdpc/ssrs-web/actions/runs/48421648943)

The beta.17 **Validate** reported `Clc.IisEnvironment` and `Clc.HttpsBinding`. Beta.18 subsequently returned `ReadyForFirstDeployment` on DEVWEB. [Beta.17 Validate run](https://github.com/clcdpc/ssrs-web/actions/runs/48450726883) · [Beta.18 Validate run](https://github.com/clcdpc/ssrs-web/actions/runs/48708546731)

The host administrator is responsible for protecting deployment records and other trusted inputs. Before authorizing the next DEV tag, confirm that the DEVWEB administrator has recorded the outcome of the beta.15 permissions review. If the review is still open, check ownership and effective permissions on `host.json` and its parent for untrusted principals that can modify, replace or delete the record. Resolve unfamiliar SIDs as needed, correct confirmed unsafe grants through separately authorized host maintenance and record the outcome. [NTFS permissions guidance](operations/README.md#post-initialization-ntfs-permissions)

Keep the site and pool stopped with automatic startup disabled until the first successful managed deployment. Follow phases 8 and 9 for the separately authorized DEV release and live acceptance. [Upstream existing-host procedure](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/setup-guide.md#existing-managed-hosts)

After beta.19 Validate and confirmation of the host prerequisites, the next intended DEV tag is `v0.1.0-dev.2` at the reviewed beta.19 consumer commit. Confirm the tag is unused and satisfies the recorded high-water ordering before creation. Preserve `v0.1.0-dev.1` at its original beta.18 commit. That run stopped at publication. Explicit recovery applies to unresolved deployment attempts. [Tag and release procedure](#8-preflight-and-deploy-an-authorized-release) · [Live acceptance](#9-verify-live-application-acceptance)

### Reconcile a failed DEVWEB initialization

This procedure applies only to a failed fresh initialization with both records absent. The historical beta.12 pilot run created `C:\ProgramData\clc-ssrs-web` and the `ssrs-web` IIS site and pool. The site ID was 29, the site had zero bindings, both startup flags were disabled and the pool was stopped. Both deployment records were absent. The prior installation was preserved at `C:\ProgramData\clc-ssrs-web.manual`. Recheck these observations on the host before remediation. [Failed pilot run](https://github.com/clcdpc/ssrs-web/actions/runs/47717331744)

Use the upstream read-only inspection to confirm that both records are still absent and the six directories are empty, administratively owned and free of links or named streams. Verify the site and pool belong to the failed fresh initialization, the site has zero bindings, both startup flags are disabled, and the pool is stopped with zero workers. Check IIS mappings for any unrelated application using the pool or failed namespace. Confirm the `.manual` backup is intact. `Clc.ExistingResources` blocks initialization over a partial scaffold. Preserve the resources until the DEVWEB owner confirms ownership and explicitly authorizes reconciliation. [Upstream failed initialization procedure](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/setup-guide.md#reconcile-a-failed-fresh-initialization)

## 6. Configure the application and IIS

Keep the site and pool stopped with both automatic startup flags disabled through first-deployment validation. Complete the remaining actions in the Initialize summary and provision external application dependencies.

### Configure IIS

1. In **IIS Manager → Application Pools**, select `ssrs-web` or the pool name chosen during commissioning. Open **Advanced Settings → Identity → Custom account → Set** and enter the approved `clcdpc\ssrs-web` account and password. The identity must match `CLC_RUNTIME_ACCOUNT`. Initialize already provisions the runtime ACLs. Administrators using direct PowerShell can optionally supply `RuntimeCredential` locally. [Upstream pool identity setup](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/setup-guide.md#3-configure-the-stopped-site-and-pool)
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
4. Leave the overrides blank. Validate reads the recorded site and pool and uses `CLC_RUNTIME_ACCOUNT` from the selected target environment.
5. Run the workflow.
6. Review the summary. For a first deployment, expect `ReadyForFirstDeployment` with the site and pool stopped. A previously deployed host that passes returns `ReadyForDeployment`. Both results describe the predeployment checks below.
7. Resolve findings and repeat **Validate**. If it reports `RecoveryRequired`, review the pending attempt through the [explicit recovery procedure](operations/troubleshooting.md#deployment-failure-and-explicit-recovery).

Validate is read-only. It checks the recorded site and pool, configured worker identity, HTTPS bindings and certificates, competing bindings, a nonempty external configuration file up to 4 MiB and deployment state. It reports clear environment mismatches when the applicable configuration is available. An empty Application directory or uncertain selector settings defer environment verification to startup and exact readiness. Validate checks required deployment-account access for IIS configuration writes and publication of application files and deployment records. A first-deployment pass requires both startup flags disabled. [Runtime permissions](operations/README.md#post-initialization-ntfs-permissions)

Managed IIS startup exercises the actual worker's credentials and permissions. Deployment validates application configuration and requires exact application readiness, including the application's startup checks for Data Protection and logging. Verify Entra sign-in, SSRS execution and any enabled SQL or delivery services during live acceptance. [Live acceptance checklist](#9-verify-live-application-acceptance)

## 8. Preflight and deploy an authorized release

Before an authorized release actor pushes a tag, confirm:

- The intended release environment has the required settings and `CLC_RUNTIME_ACCOUNT`. Its runner is online with the correct target label.
- Host **Validate** passed and the required external configuration is provisioned.
- The exact intended source commit contains the expected tagged release workflow and consumer configuration. The intended version tag is unused locally and remotely.

Use the version format for the target you validated. Check the recorded version high-water mark before the first managed deployment or an upgrade. If a version is recorded, choose a higher one. The version components range from 0 to 9999 and prerelease ordinals range from 1 to 9998, without leading zeroes.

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
12. Review the verified and unsuccessful counts. At each startup check the toolkit probes `/health/ready` on eligible local IIS addresses while keeping the binding's hostname, port, HTTP Host header, TLS SNI and normal certificate validation. Public DNS, proxies, Cloudflare and other servers cannot satisfy this local check. Every binding must pass structural and certificate checks. Deployment requires at least one exact response for this application, release, source commit, runtime environment and configuration revision, with a single worker. Check external access and sign-in for each intended hostname in phase 9. [Toolkit readiness and capacity checks](https://github.com/clcdpc/clc-deployment/blob/8aea59e0f53bc5c403e88db5a824b291a9db5241/docs/deployment.md#routine-deployment)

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
