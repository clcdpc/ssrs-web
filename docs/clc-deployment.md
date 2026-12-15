# SSRS Web Deployment and Commissioning Guide

| Starting point | Next action |
| --- | --- |
| First installation | Commission DEV first. Repeat [steps 1–7](#1-verify-github-configuration) on a separate Production server. |
| Existing dedicated IIS installation without current records | Verify steps 1–4, then [adopt the site and pool](#existing-managed-hosts). |
| Routine release on a commissioned host | [Validate](#7-validate-the-deployment-host), [push one authorized tag](#8-preflight-and-deploy-an-authorized-release), then [verify the result](#9-verify-live-application-acceptance). |
| Failed deployment, pending attempt or uncertain state | Preserve the host records. Follow [retry and recovery](operations/troubleshooting.md#deployment-failure-and-explicit-recovery) before any further release. |

Use protected `master` for commissioning. Both targets run ASP.NET Core in `Production`. Arrange repository administration, elevated host access and a separate approved IIS identity. Each target needs its own runner, configuration, permissions and deployment records. Keep passwords and operational files off GitHub.

## 1. Verify GitHub configuration

Use repository administrator access in `clcdpc/ssrs-web`. Use the actual Windows hostname as the GitHub runner name. Treat the settings below as repository policy. Confirm their live values before commissioning.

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

7. Under **Environment variables** in each target, set the required nonblank `CLC_RUNTIME_ACCOUNT`. Optionally set `CLC_HTTPS_BINDINGS` using that server's approved bindings and installed certificates. [GitHub configuration variables](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/use-variables#creating-configuration-variables-for-an-environment) · [HTTPS binding input](operations/README.md#https-binding-input)
8. Remove every repository and organization definition of both variables, including empty definitions. Check both scopes independently even if admission succeeds. An empty repository definition can mask an organization value. [GitHub variable precedence](https://docs.github.com/en/actions/reference/workflows-and-actions/variables#configuration-variable-precedence)

Commissioning uses `deployment: false`. Save the workflow summary, host operation log and protected local records. Tagged releases use [GitHub deployment tracking](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/deploy-to-environment).

## 2. Prepare the Windows server

Use an elevated x64 Windows PowerShell console on the intended host. Treat the server build and module version below as operator checks even if preflight succeeds. Verify native ProgramData is on a fixed local NTFS volume. Reserve `clc-ssrs-web` there for the portal. Keep other IIS content roots separate, including aliases, shares and redirected paths.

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
6. Open a new console and verify that `pwsh` resolves to the approved global installation. Step 5 confirms resolution in the service job.

   ```powershell
   Get-Command pwsh -CommandType Application | Select-Object -ExpandProperty Source
   ```

7. Confirm outbound HTTPS connectivity on port 443 to the required GitHub Actions destinations through the host's approved network or proxy configuration. [GitHub runner connectivity requirements](https://docs.github.com/en/actions/reference/runners/self-hosted-runners#communication)

<a name="existing-runner-only"></a>

## 3. Register or verify the GitHub runner

Use a dedicated repository-scoped runner. Eligible repository workflows run with the deployment account’s enabled local Administrators token. Reserve this account for deployment. Use a separate least-privilege, nonadministrator AD account for IIS.

For a fresh installation, confirm there is no matching repository runner or configured local installation. If one exists, use [existing runner maintenance](operations/troubleshooting.md#existing-runner-only).

1. On the Windows server, record the hostname returned by either command.

   ```powershell
   hostname
   # PowerShell alternative
   $env:COMPUTERNAME
   ```

2. In `clcdpc/ssrs-web`, open **Settings → Actions → Runners → New self-hosted runner**. Select **Windows** and **x64**. [GitHub runner registration](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/add-runners#adding-a-self-hosted-runner-to-a-repository)
3. In an elevated PowerShell console, follow GitHub's download, checksum and extraction instructions into the dedicated runner installation directory. After supported removal, reuse the existing installation.
4. From that directory, run GitHub's generated `config.cmd` registration command with the repository URL and short-lived token. Use these settings at the prompts.

   - **Scope** is repository `clcdpc/ssrs-web`.
   - **Runner group** is **Default**. Where **Workflow access** is shown, use **All workflows**.
   - **Runner name** is the hostname from step 1, for DEV and Production alike.
   - **Work folder** is `_work`.
   - **Additional label** is the target's runner label from step 1. GitHub adds `self-hosted`, `Windows` and `X64`.
   - **Run as a service** is **Yes**. Enter the approved deployment account and its password at the service prompts.

## 4. Verify the runner service

1. In Windows **Services**, locate the GitHub Actions runner. Match **Path to executable** to the installation and **Log On As** to the deployment account. Confirm **Running** or start the matching service.
2. In the repository's **Settings → Actions → Runners**, confirm the runner is online and shows **Idle** when free. [GitHub runner status](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/monitor-and-troubleshoot#checking-the-status-of-a-self-hosted-runner)
3. Compare the registered runner name with the Windows hostname from step 3.
4. Verify all four labels. Only the intended host should carry its target label. Both host workflows select on `self-hosted`, `Windows`, `X64` and that target label.
5. Verify that the runner service account can run Git and the approved PowerShell from its PATH. The workflow uses Git to verify the consumer and toolkit checkout commits. After installing Git, updating either tool or changing the runner service environment, restart the idle runner service and check resolution again.

   ```powershell
   git --version
   pwsh -NoLogo -NoProfile -NonInteractive -Command 'Get-Process -Id $PID | Select-Object -ExpandProperty Path
       $PSVersionTable.PSVersion.ToString()
       [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture'
   ```

<a name="https-binding-input"></a>

## 5. Preview and initialize IIS

For an existing installation, use [adoption or validation](#existing-managed-hosts). For a new installation, install the approved certificates and chain before requesting HTTPS bindings, or defer binding to step 6.

1. Open **Actions → [Initialize Deployment Host](../.github/workflows/initialize-deployment.yml) → Run workflow**. Select protected `master`, target **DEV** or **Production**, operation **Preview**. Leave **Adopt existing** unchecked.
2. Leave overrides blank for site and pool `ssrs-web` and the target's `CLC_HTTPS_BINDINGS`. Override `site-name` and `pool-name` independently if needed. `https-bindings` replaces the entire list for this dispatch. Use `[]` to defer. [Binding format](operations/README.md#https-binding-input)
3. Run **Preview**. Match the runner and machine names in **Set up job** to the host. Check the approved shell path in **Verify stable PowerShell on the runner** and the [toolkit revision](operations/README.md#release-and-toolkit-reference). Review the planned IIS settings, permissions, certificate stores and thumbprints, and outstanding administrator actions. Confirm Preview left IIS and storage unchanged.
4. Check the status before continuing.

   - `Preview` — run **Initialize** with the same branch, target and overrides. Expect `InitializedNeedsConfiguration`.
   - `AlreadyInitialized` on either run — preserve the existing resources and finish any outstanding [configuration](#6-configure-the-application-and-iis) before [Validate](#7-validate-the-deployment-host).
   - `Blocked` or failure — preserve any partial scaffold and [resolve the findings](operations/troubleshooting.md#startup-troubleshooting-and-deployment) before continuing.

5. On the host, compare the result with the [IIS settings](operations/README.md#host-setup) and [worker grants](operations/README.md#post-initialization-ntfs-permissions). Verify these fresh resources before continuing.

   - Under native ProgramData `clc-ssrs-web`, confirm sibling `Application`, `Config`, `Keys`, `Logs`, `Inbox` and `Deployment` directories. Match `Deployment\host.json`'s `siteId` to IIS and confirm `Deployment\state.json` exists.
   - The site root points to `Application` and uses the dedicated pool. Both automatic startup flags are off. The pool is stopped with zero workers and still uses `ApplicationPoolIdentity`. A bound site must be stopped with the approved certificates. Only during unbound initialization may it report `Unknown` or `Unavailable`.

Continue to [configure the application and IIS](#6-configure-the-application-and-iis).

### Existing managed hosts

**Current records** — go directly to [Validate](#7-validate-the-deployment-host). Do not archive current records, reinitialize to change settings or adopt over an unresolved attempt.

**First adoption** — use an authorized exclusive maintenance window. Confirm no release, commissioning or recovery operation is running or queued and no manual operation holds the target lock. Maintain exclusivity through validation.

1. Confirm the existing dedicated site points to the native `Application` directory. Verify an Integrated x64 pool with one worker and the expected `SpecificUser` account. Inspect all application files, including hidden entries. Preserve the prior site, credentials, bindings, ACLs and persistent data.
2. Require absent or empty `Deployment` storage. If migrating obsolete records, have the administrator establish that they are superseded, preserve the evidence and archive the entire obsolete directory at an unused protected path outside the managed root. Stop if provenance or recovery status is uncertain. [Toolkit adoption](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#adopt-an-existing-host)
3. In **Initialize Deployment Host** on protected `master`, select the target and check **Adopt existing**. Supply existing names if different from `ssrs-web`. Leave `https-bindings` blank. Run **Preview**, inspect the step log and expect `Preview`. Then run **Initialize** with identical inputs. Expect `Adopted` and new `host.json` and `state.json`. Adoption preserves existing IIS settings and permissions.
4. Review [configuration](#6-configure-the-application-and-iis) in place and [Validate](#7-validate-the-deployment-host) with adoption unchecked. If blocked, [inspect the findings](operations/troubleshooting.md#startup-troubleshooting-and-deployment).

[Adoption inputs and command equivalents](behavior/deployment.md#adoption-inputs)

## 6. Configure the application and IIS

Use an elevated PowerShell session on the intended server. For a first deployment, keep the site and pool stopped with both automatic startup flags disabled through validation. Complete the remaining actions in the Initialize summary and provision external application dependencies.

### Configure IIS

1. **Fresh host only.** In **IIS Manager → Application Pools**, select `ssrs-web` or the pool name chosen during commissioning. Open **Advanced Settings → Identity → Custom account → Set** and enter the approved `clcdpc\ssrs-web` account and password. The identity must match `CLC_RUNTIME_ACCOUNT`. [Upstream pool identity setup](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#complete-application-provisioning)
2. **All hosts.** On adoption, verify the existing identity matches `CLC_RUNTIME_ACCOUNT` without resetting credentials. Verify the account's effective Windows logon right for the configured IIS process model. The default `LogonBatch` requires **Log on as a batch job**. `LogonService` requires **Log on as a service**. Check effective domain Group Policy and applicable deny rights for the account and its groups. Grant only the required right through the approved Windows administration procedure. [IIS process model](https://learn.microsoft.com/en-us/iis/configuration/system.applicationhost/applicationpools/add/processmodel)
3. If bindings were deferred, configure one or more HTTPS bindings with explicit portal DNS hostnames and ports. Use SNI for names sharing an address and port and a current, trusted hostname-matching Local Computer certificate with a private key for each binding. Confirm the site reports `Stopped` after binding. Configure DNS and maintain the certificates and their intermediates for all intended clients. The Windows hostname identifies the GitHub runner. IIS supplies the portal hostnames.
4. Verify the intended `Production` runtime settings, site Anonymous Authentication and applicable ANCM and pool policies. Use approved maintenance for any required changes to an existing host. Retain one-worker in-process hosting and keep detailed errors, routine stdout logging, request/body tracing and query logging disabled. [IIS hosting settings](operations/README.md#host-setup)
5. Inspect the effective site-level IIS request limits and align the portal's report link byte limits. After deployment, verify boundary-sized clipboard and subscription links through the public HTTPS endpoint. [Report link hosting and live checks](operations/README.md#report-link-hosting)

<a name="toolkit-operating-boundaries"></a>

### Prepare storage and permissions

Reserve `Application` for replaceable content only. Check aliases, shares and redirects for overlap. Keep required state outside this tree and out of alternate streams. [Storage and file verification limits](behavior/deployment.md#toolkit-operating-boundaries)

1. Resolve the application root on the server using the native ProgramData known folder. Keep this variable for configuration provisioning.

   ```powershell
   $appDataDirectory = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'clc-ssrs-web'
   $appDataDirectory
   ```

2. Inspect ownership and inheritance in **Security → Advanced**. Confirm the commissioned worker access and administrative control of protected paths. For adoption or corrective maintenance, compare effective grants with the table and resolve differences with the host administrator. [NTFS permission reference](operations/README.md#post-initialization-ntfs-permissions)

### Provision external application configuration

Provision the file before deploying the managed application.

1. Obtain `src/SsrsPortal/application.Example.json` from a checkout of the approved source revision for the intended release, or save the raw file from that commit in GitHub. [Configuration example](../src/SsrsPortal/application.Example.json)
2. For a fresh installation, create `Config\application.json` in the initialized application root. Supply the absolute path to the example. The copy fails if the destination exists. [External configuration provisioning](operations/README.md#external-configuration-provisioning)

   ```powershell
   $reviewedExample = Read-Host 'Enter the absolute path to the reviewed application.Example.json'
   $configFile = Join-Path $appDataDirectory 'Config\application.json'
   [IO.File]::Copy($reviewedExample, $configFile, $false)
   ```

   **Existing configuration only.** Skip the copy and review the file in place. Apply the [upgrade checklist](operations/README.md#protecting-and-changing-configuration), including removal of legacy logging and subscription link settings.

3. Restrict the file to administrative control and worker read access before entering credentials. Store secrets in the protected external file. Keep them out of command lines, GitHub variables, source control and the managed `Application` directory.
4. Set `AllowedHosts` to the approved portal hostnames separated by semicolons, without ports. Include each IIS hostname intended to serve this portal.
5. Configure the SSRS endpoint and catalog. [SSRS access and catalog policy](operations/README.md#shared-catalog-policy)

   - Set `Portal:ReportServer` to the approved HTTPS `/ReportServer` endpoint.
   - Set `Portal:ReportAccessPolicy` to `GlobalBlocklist` and enter `AllowedRoots` and `ExcludedPrefixes`.
   - Keep `Portal:UseMock` and `Portal:TestAuth` false.
   - Confirm the actual worker account has minimum read-properties, view and execute permissions on roots, ancestors, reports, linked targets, data sources and subreports. Block aliases separately.

6. Configure the approved organizational multi-tenant Entra registration. [Entra registration and assignment](operations/README.md#registration-and-assignment)

   - For every hostname intended for Entra sign-in, register its HTTPS origin plus `/signin-oidc` as a Web redirect URI. Include the portal port if nondefault.
   - Require assignment and confirm tenant consent and assignment of the exact `ReportViewer` role.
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

1. In **Actions → Initialize Deployment Host → Run workflow**, select protected `master` and the intended target. Choose **Validate**, uncheck **Adopt existing** and leave overrides blank. The workflow reads recorded IIS names and the target environment's `CLC_RUNTIME_ACCOUNT`.
2. Review the summary and step log, including environment warnings. Expect `ReadyForFirstDeployment` for a new installation or `ReadyForDeployment` with a successful receipt. Resolve findings and repeat Validate. For `RecoveryRequired` or any pending attempt, [inspect deployment state](operations/troubleshooting.md#deployment-failure-and-explicit-recovery).
3. Independently confirm the external file, worker permissions, profile, logon rights and every binding. Before first deployment verify both resources stopped, zero workers and both startup flags off. Rerun Validate after binding changes.

Validate is read-only. A ready result does not prove those manual checks. The staged application validates settings before cutover. IIS startup exercises the actual worker and exact readiness. [What each check establishes](behavior/deployment.md#validation-and-readiness)

## 8. Preflight and deploy an authorized release

Only an authorized release actor may push. A DEV or stable tag triggers unattended deployment. Before creating one, confirm all of the following.

- [Validate](#7-validate-the-deployment-host) passed, the target environment has the correct `CLC_RUNTIME_ACCOUNT`, and the matching runner is online with its unique target label.
- The approved configuration is in place. Back up persistent state, review [configuration migrations](operations/README.md#protecting-and-changing-configuration) and coordinate session loss and [subscription work](operations/subscriptions.md#upgrades-and-maintenance). Check free space for staging and backup.
- Verify the exact source, [workflow](../.github/workflows/release.yml) and [consumer pin](../.clc/release.json). Before exposing the release to network users, ensure access to [corresponding source and license](licensing-and-distribution.md#source-for-network-users).

Use the version format for the target you validated. If the host has a successful receipt, choose a higher version for an upgrade. The version components range from 0 to 9999 and prerelease ordinals range from 1 to 9998, without leading zeroes.

- `vMAJOR.MINOR.PATCH-dev.N` deploys to DEV. Authorized DEV tags may select unmerged commits.
- `vMAJOR.MINOR.PATCH` deploys to Production and requires protected `master` ancestry.
- `vMAJOR.MINOR.PATCH-beta.N` and `vMAJOR.MINOR.PATCH-rc.N` publish artifacts only. The deployment commands below intentionally accept only DEV and Production tags.

1. In a Git clone with `origin` pointing to `clcdpc/ssrs-web` for fetch and push, select the target that passed host validation and enter the full SHA of the reviewed commit. Check both URLs with `git remote -v`. Use the same PowerShell session through step 6 and stop on any error.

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

   **Only if the DEV commit is missing after the fetch**, fetch a branch (`refs/heads/<branch>`) or pull request head (`refs/pull/<number>/head`) on `origin` that contains it. Then repeat step 1 with the same reviewed SHA. If the commit is only in another clone, have the source owner push it to a branch you can fetch from `origin`.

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

7. Open the **Release and deploy SSRS Web tag** run in **Actions**. Match its tag and source commit. For an early failure, [check qualification and publication](operations/troubleshooting.md#release-verification). [Tagged release workflow](../.github/workflows/release.yml)
8. Verify the GitHub-hosted `package` job qualified the application and uploaded its release package.
9. Verify publication succeeded and the GitHub Release for that tag is marked **Immutable**. Record the published `release.zip` SHA-256 digest. [GitHub immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases)
10. Verify the shared deployment ran unattended on the Windows runner named for the intended host and returned `Deployed`. For a failure, preserve the run summary and consult [explicit recovery](operations/troubleshooting.md#deployment-failure-and-explicit-recovery).
11. Confirm the site and pool are **Started**, one worker is running and both automatic startup flags are enabled. Inspect the deployment job for exact readiness and the final IIS state. [Release and toolkit reference](operations/README.md#release-and-toolkit-reference)
12. Compare `Deployment\state.json`'s successful receipt with the tag, commit and published digest. Confirm there is no pending cutover. Review the `readiness` results for verified and unsuccessful endpoints. One matching local HTTPS response can suffice, so check every intended hostname through the normal client route in [step 9](#9-verify-live-application-acceptance).

## 9. Verify live application acceptance

Record each applicable milestone separately. On routine releases, verify the new receipt and live behavior. Reserve failure exercises for isolated DEV.

1. **Host initialized.** Retain the initialization summaries and local IIS and storage observations. For a fresh host, verify Preview left IIS and storage untouched, then confirm both records and the scaffold checks from step 5.
2. **Host validated.** Retain the `ReadyForFirstDeployment` or `ReadyForDeployment` summary and the evidence for runtime permissions, bindings and the expected IIS state.
3. **First deployment successful.** Retain the successful receipt, release digest, IIS startup and exact HTTPS readiness result from step 8.
4. **Live application acceptance completed.** Record the evidence for each applicable check below.

- From the deployment host, verify anonymous HTTPS `/health/ready` on every intended hostname and port. Expect HTTP 200, `readinessContractVersion=2`, `status=ready`, `applicationId=ssrs-web`, `releaseId` (tag with dots replaced by hyphens), `sourceCommit` (full SHA) and `runtimeEnvironment=Production`. Exercise sign-in on each intended OIDC origin.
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

### DEVWEB fresh-state handoff

The one-time migration is historical. DEVWEB reported `Adopted` and subsequently `Deployed` for `v0.1.0-dev.3`. Preserve the records and all published tags. [Evidence and remaining acceptance](behavior/deployment.md#devweb-adoption) · [Routine validation](#7-validate-the-deployment-host)
