# Release identity, IIS and recovery

[Commissioning](../clc-deployment.md) · [Release procedure](../operations/releases.md) · [Pins and contracts](../operations/README.md#release-and-toolkit-reference) · [Incident response](../operations/troubleshooting.md#deployment-failure-and-explicit-recovery)

## Authority and isolation

The [initialization workflow](../../.github/workflows/initialize-deployment.yml) admits the configured repository, workflow path and matching workflow SHA on protected `master`. The hosted admission job has no environment. Either commissioning variable resolving to any nonempty value there (even whitespace) blocks all operations, including requests with a binding override. Passing this test cannot exclude a shadowed definition. Administrators remove both variables from both broader scopes.

The host job and tracked deployments share the target environment, runner labels and per-target queue. Commissioning uses `deployment: false` to suppress GitHub deployment creation. The pinned wrapper handles fresh Preview, Initialize and Validate. Adoption verifies the consumer and toolkit pin and calls the public initializer directly so it can preserve administrator-owned IIS settings. The queue cannot exclude a separate manual invocation. Initialization uses a host mutex, deployment and recovery take a target lock, and Validate only probes that lock.

Fresh provisioning records the site ID, names and target. Repeating matching inputs returns `AlreadyInitialized` without reapplying grants or tuning. Adoption records the existing site and pool against fresh state. Neither result certifies readiness. Administrators retain responsibility for rights, passwords, effective ACLs and site policy.

GitHub policy references for [commissioning](../clc-deployment.md#1-verify-github-configuration) include [GitHub ruleset reference](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets), [GitHub release immutability settings](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes), [GitHub environment settings](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments), [GitHub configuration variables](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/use-variables#creating-configuration-variables-for-an-environment), [GitHub variable precedence](https://docs.github.com/en/actions/reference/workflows-and-actions/variables#configuration-variable-precedence), [GitHub deployment tracking](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/deploy-to-environment), [GitHub runner status](https://docs.github.com/en/actions/how-tos/manage-runners/self-hosted-runners/monitor-and-troubleshoot#checking-the-status-of-a-self-hosted-runner).

## Adoption inputs

Use [the adoption procedure](../clc-deployment.md#existing-managed-hosts) only with fresh deployment storage. For a new adoption with default names, the following GitHub CLI dispatches correspond to the three UI actions. From an authorized workstation select the actual target. **Run one dispatch at a time** and wait for its result in Actions. Never repeat adoption on a managed host.

```powershell
$target = Read-Host 'Target (DEV or Production)'
if ($target -cnotin 'DEV','Production') { throw 'Check the intended target.' }
gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=$target -f operation=Preview -f adopt-existing=true
```

After reviewing a successful `Preview` for the correct existing site and pool, dispatch Initialize.

```powershell
gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=$target -f operation=Initialize -f adopt-existing=true
```

After `Adopted`, verify the records and complete provisioning before Validate.

```powershell
gh workflow run initialize-deployment.yml --repo clcdpc/ssrs-web --ref master -f target=$target -f operation=Validate -f adopt-existing=false
```

For maintainers tracing the pinned PowerShell calls, `$hostInputs` contains `ApplicationId=ssrs-web`, `TargetId` from the environment name, `ExpectedRuntimeAccount` from `CLC_RUNTIME_ACCOUNT` and `RuntimeEnvironment=Production`. The workflow uses `Initialize-ClcDeploymentHost -Operation Preview @hostInputs -AdoptExisting` followed by the same call with `-Operation Initialize`. Optional `SiteName` and `ApplicationPoolName` apply only to those two operations. Validation calls `Test-ClcDeploymentHost @hostInputs` without overrides. The toolkit also supports local `RuntimeCredential` for fresh provisioning only. The GitHub procedure defers credentials to IIS Manager.

## From tag to receipt

Hosted package creation, publication and routing use the pinned toolkit's scratch selector. It verifies that `RUNNER_TEMP` is writable NTFS and falls back to the runner account's `LocalApplicationData` if needed, including when the temporary volume uses ReFS. If selection fails, check both locations for writable NTFS. [Pinned scratch selector](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/tools/HostedScratch.ps1)

Repository rules control tag creation, updates and deletion. The [producer](../../.github/workflows/release.yml) checks the push event, repository, tag, workflow path, checkout, workflow SHA, producer job and shared revision. Stable releases require protected `master` ancestry. [ReleaseTarget](../../src/SsrsPortal/Configuration/ReleaseTarget.cs) compares the compiled tag and target. DEV and stable packages bind to `ssrs-web-dev` and `ssrs-web-production` respectively. Beta and RC have no runnable target. Runtime environment selection cannot retarget a package.

The application uses its normal .NET and npm locks for qualification. The Windows release restore uses `src/SsrsPortal/packages.release.lock.json`. Qualification hashes the SDK-selected lock, verifies its bytes after locked restore and publishes that exact graph. The package records the digest in `build.dependencyLockSha256`. The subscription administrative setup archive is a separate artifact tied to the same source commit. [Release qualification](../../scripts/release/Publish-QualifiedPortal.ps1)

The hosted `package` job uploads `release.zip` and a separate `ssrs-web-administrative-setup-<run>-<attempt>` artifact for 30 days. The [shared workflow](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/.github/workflows/application-release.yml) verifies producer run, attempt and artifact ID and publishes the verified bytes immutably. Routing and deployment receive the archive digest. The dedicated target checks the downloaded Release asset and expected repository, source, tag and target. This separates the short lifetime of Actions artifacts from [deployment retries](../operations/troubleshooting.md#release-verification).

The [qualified publish](../../scripts/release/Publish-QualifiedPortal.ps1) omits the child ANCM shutdown attribute to inherit the locked 60-second site policy across replacement and restore. Ordinary publishes retain the explicit value. A 90-second pool limit surrounds the ANCM budget, a 45-second application shutdown and 30-second Hangfire shutdown. One worker and non-overlapping recycling protect process-local execution state and single-writer log rotation. See [host settings](../operations/README.md#host-setup) and [notice generation](../licensing-and-distribution.md#third-party-and-binary-notices).

## Validation and readiness

Existing `DOTNET_ENVIRONMENT` and consistent dual selectors are supported and preserved. Validate ignores unrelated .NET variables. It can warn when machine, pool default, pool and ANCM selectors yield a single recognized conflicting value. Conflicting inputs or unreadable settings can leave no warning. Startup determines the runtime environment in uncertain cases, and exact readiness verifies that it is `Production`. [Toolkit IIS hosting checks](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#iis-hosting-checks)

Read-only **Validate** checks effective access for the deployment account and verifies the configured IIS worker identity by SID. A successful **Validate** leaves the worker's effective access to `Application`, `Config`, `Keys` and `Logs` unverified. Application startup exercises runtime file access under the actual worker by reading configuration, decrypting persistent keys and verifying log writes. Adoption and matching **Initialize** preserve existing ACLs and ownership. [Toolkit runtime access policy](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#runtime-access-policy)

| Stage | Evidence and limits |
| --- | --- |
| [Read-only Validate](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Public/Test-ClcDeploymentHost.ps1) | [Host context](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Private/Host.ps1) checks recorded resources, storage isolation, pool geometry and SpecificUser SID, local HTTPS candidates and hosting prerequisites. Validate checks in-process hosting as applicable, deployment directory creation rights and the lock. An observed selector mismatch can be a warning. A stopped host can pass without a usable application file or credentials. |
| [Staged validator](../../src/SsrsPortal/Configuration/DeploymentContract.cs) | Before shutdown, the deployment identity runs the release validator against the conventional external path. It checks compiled identity, configuration sources, settings and key path separation without starting the app, writing keys or contacting dependencies. Both targets reject browser diagnostics with `Portal.Diagnostics.ShowDetailsInBrowser.MustBeFalse`. |
| [Worker startup](../../src/SsrsPortal/Program.cs) | The real IIS process loads settings, exercises enabled file logging and verifies persistent Windows keys. Enabled subscriptions check SQL schemas. The [readiness middleware](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment.AspNetCore/DeploymentReadiness.cs) requires a deployable identity, open gate and started host that is not stopping. Anonymous `GET /health/ready` returns contract 2, HTTP 200 when ready or 503 when unavailable. |
| [Local probe](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Private/Application.ps1) | The toolkit connects to local IIS addresses while retaining hostname, port, HTTP Host, TLS SNI and certificate validation. Public DNS, proxies, Cloudflare and other servers cannot satisfy the check. Within 120 seconds at least one response must match application, release, commit and runtime environment with the site and pool started and exactly one worker. |

[Fresh binding planning](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Private/Iis.ps1) checks proposed certificates and local addresses. The ordinary binding snapshot instead collects eligible local endpoints. A ready host or successful deployment cannot certify every binding. Verify every hostname and certificate, redirects and sign-in through the client route. Neither validator nor local readiness proves SSRS, delivery or [live acceptance](../live-acceptance.md).

## Cutover and recovery state

The [routine deployment](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/deployment.md#routine-deployment) uses the [deployment command](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Public/Invoke-ClcIisDeployment.ps1) to stage, verify, validate and recheck the payload before changing IIS. Under native ProgramData `clc-ssrs-web\Deployment`, `state.json` separates the last successful `current` receipt from `pending`. `Deployment\attempt-<ID>` directories retain staging, backups and evidence.

1. Persist intent with the prior IIS states and startup flags. Until `pending.backupSha256` is recorded, replacement is unauthorized. An interrupted shutdown can be reconciled by restoring the previous IIS state.
2. Disable automatic startup, stop the site and pool, confirm zero workers and verify the backup. Persist its digest before replacing files. A pending digest requires explicit recovery even if replacement might not have started.
3. Verify installed files, start IIS and check readiness. [Startup](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Private/Deployment.ps1) enables automatic startup, checks worker continuity and repeats readiness if the observed worker changed. It then verifies running states, worker count and startup flags.
4. Save the receipt and clear pending state. The receipt binds tag, repository, source commit, archive digest, environment, producer workflow/run/attempt, toolkit, ready time, deployment attempt and backup attempt. A failed final write requires inspection of durable state and IIS.

[Restore](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/src/Clc.Deployment/Public/Restore-ClcIisDeployment.ps1) records the reason and verifies the backup and restored tree before activating a previous release. Repair forward retains the original backup, so deployment and backup attempt IDs can differ. The successful receipt governs ordering even after restore. Repair must also satisfy the pending version. Older versions fail. Equal versions require identical tag, repository, source and bytes on the same channel.

## Toolkit operating boundaries

Configuration, keys and logs must remain isolated from `Application` and `Deployment`, including nested redirects. Application configuration and key paths also have [local storage restrictions](../operations/README.md#persistent-data-protection-keys).

Keep the managed `Application` directory dedicated to SSRS Web and all required persistent state outside it. The overlap check cannot exhaustively resolve unusual UNC forms, including IPv6 or extended UNC representations. Avoid case-only renames of entries with special explicit ACLs. Preservation or restoration of named NTFS alternate data streams is unspecified. [Toolkit host setup](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/setup-guide.md#prepare-the-host) · [File verification contract](https://github.com/clcdpc/clc-deployment/blob/35c62247da6891725c725f77006d361710212182/docs/contracts.md#release-and-readiness-formats)

## DEVWEB adoption

[`v0.1.0-dev.2`](https://github.com/clcdpc/ssrs-web/actions/runs/48789282843) published, then attempt `420d3c6a-f481-4786-a756-c49a37068a4f` stopped during application validation before replacement or activation. The old handoff addressed obsolete pre-installation records on a host without a successful receipt. Its paths were `C:\ProgramData\clc-ssrs-web\Application` and `C:\ProgramData\clc-ssrs-web\Config\application.json`. Resolve native ProgramData independently on other servers. It called for preserving persistent data, disabling browser diagnostics and adopting the existing IIS installation.

The protected-master [host run](https://github.com/clcdpc/ssrs-web/actions/runs/48914768929) reported `Adopted` on DEVWEB. [`v0.1.0-dev.3` attempt 5](https://github.com/clcdpc/ssrs-web/actions/runs/48892177537/job/150441265620) reported `Deployed`, started site and pool and verified local HTTPS for [the immutable release](https://github.com/clcdpc/ssrs-web/releases/tag/v0.1.0-dev.3). Preserve the host records and earlier tags. The logs do not establish every manual migration step, a separate Validate run, live application acceptance, recovery exercises or Production rollout.
