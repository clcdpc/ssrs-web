# Deploy SSRS Web

## Deploy to DEV or Production

**Pushing a tag deploys unattended.** Only authorized release actors may proceed. Both [commissioned targets](../clc-deployment.md) run in `Production`.

| Target | Environment and runner label | Tag | Reviewed source |
| --- | --- | --- | --- |
| DEV | `ssrs-web-dev` | `vMAJOR.MINOR.PATCH-dev.N` | May be unmerged |
| Production | `ssrs-web-production` | `vMAJOR.MINOR.PATCH` | Protected `master` history |

1. Check native ProgramData `clc-ssrs-web\Deployment\state.json`. [Stop for pending or uncertain state](troubleshooting.md#deployment-failure-and-explicit-recovery). Choose an unused version above `current.release.tag` if present.
2. Coordinate session loss and [subscription work](subscriptions.md#upgrades-and-maintenance). Back up Config, Keys, Logs and affected SQL data. Check staging and backup space, apply [configuration migrations](README.md#protecting-and-changing-configuration) and arrange [source and license access](../licensing-and-distribution.md#source-for-network-users) before exposure.
3. [Validate](#validate-the-host), [push one guarded tag](#create-and-push-one-tag) at the reviewed full SHA, then [verify the release](#verify-the-release).

## Validate the host

- **Routine release** — verify the commissioned host in place. Leave IIS, credentials and files unchanged during validation.
- **First deployment** — complete [application and IIS configuration](../clc-deployment.md#6-configure-the-application-and-iis) first. Keep the site and pool stopped with zero workers and both automatic startup flags off through validation.

1. Check [environment settings and `CLC_RUNTIME_ACCOUNT`](../clc-deployment.md#1-verify-github-configuration). Confirm only the intended online runner carries the target label.
2. In **Actions → [Initialize Deployment Host](../../.github/workflows/initialize-deployment.yml) → Run workflow** select protected `master`, the target and read-only **Validate**. Leave adoption unchecked and overrides blank.
3. Match machine and IIS names. Review the summary, logs and warnings. Expect `ReadyForDeployment` with a current receipt or `ReadyForFirstDeployment` without one. [Stop for RecoveryRequired or any pending attempt](troubleshooting.md#deployment-failure-and-explicit-recovery), even if ready.
4. Even if **Validate** reports ready, check these settings manually on the target.
   - Check the existing `clc-ssrs-web\Config\application.json` under native ProgramData against the [file requirements](README.md#file-format-and-startup) and [application settings](README.md#configuration-reference) for the intended release.
   - Verify [effective worker permissions](README.md#post-initialization-ntfs-permissions), [profile loading and the `Production` environment](README.md#host-setup).
   - Check [account logon rights and all IIS bindings](../clc-deployment.md#configure-iis), including hostnames, ports and HTTPS certificates.

[Correct findings](troubleshooting.md#startup-troubleshooting-and-deployment) and repeat after fixes or binding changes. Save the read-only result and manual checks. If prepared to release, [continue to tagging](#create-and-push-one-tag).

## Verify the release

1. In **Actions → [Release and deploy SSRS Web tag](../../.github/workflows/release.yml)** match tag and SHA. Confirm hosted `package` qualification and upload, successful publication and an [Immutable](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases) Release. Record the published `release.zip` SHA-256. [Hosted failure](troubleshooting.md#release-verification)
2. Require tracked `Deployed` on the intended runner. Match `Deployment\state.json` → `current.release` fields `tag`, `sourceCommit` and `archiveSha256` to the publication. Confirm `pending` null, site and pool **Started**, one worker and both startup flags on.
3. Save receipt and readiness results, including unsuccessful endpoints. One local success can suffice. From the host check anonymous HTTPS `GET /health/ready` on **every hostname and port**. Require HTTP 200, `readinessContractVersion=2`, `status=ready`, `applicationId=ssrs-web`, `releaseId` (tag with dots replaced by hyphens), full `sourceCommit` and `runtimeEnvironment=Production`.
4. Verify worker identity and logs. Through normal client routes check HTTPS, redirects and staff sign-in at each intended origin, browse the catalog and run a known report. Check enabled [polling](catalog-monitor.md#check-or-disable-monitoring) and [delivery workers](subscriptions.md#check-startup).

Preserve evidence and [diagnose any discrepancy before retrying](troubleshooting.md). Record [live qualification](../live-acceptance.md) separately.

## Create and push one tag

After [preparation and validation](#deploy-to-dev-or-production), run the entire PowerShell block in your Git clone. **The block creates and pushes the tag as soon as the checks pass.** Leave any prompt blank to cancel. Stop on any error.

- Enter the validated target only if both fetch and push for `origin` point to `clcdpc/ssrs-web`.
- Enter the full reviewed commit SHA. Before entering the tag, inspect the displayed commit, release workflow and consumer configuration, including the shared revision pin. Stop if either file is missing or anything differs from the intended release.
- Use 0–9999 per version component and 1–9998 for `N`, without leading zeroes. `vMAJOR.MINOR.PATCH-beta.N` and `vMAJOR.MINOR.PATCH-rc.N` only publish artifacts and are excluded here.

```powershell
& {
    $ErrorActionPreference = 'Stop'
    git remote -v
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the Git remotes.' }

    $target = Read-Host 'If both origin URLs match clcdpc/ssrs-web, enter the validated target (DEV or Production)'
    switch -CaseSensitive ($target) {
        'DEV' { git fetch --no-tags origin }
        'Production' { git fetch --no-tags origin refs/heads/master:refs/remotes/origin/master }
        default { throw 'Enter DEV or Production.' }
    }
    if ($LASTEXITCODE -ne 0) { throw 'Could not fetch the release source from origin.' }

    $sourceCommit = Read-Host 'Enter the full reviewed source commit SHA'
    if (!$sourceCommit) { throw 'Enter the full reviewed commit SHA.' }
    $resolvedCommit = git rev-parse --verify --end-of-options "$sourceCommit^{commit}"
    if ($LASTEXITCODE -ne 0 -or $resolvedCommit -cne $sourceCommit) {
        throw 'Enter the full SHA of an available commit.'
    }

    git show --no-patch --format=fuller $sourceCommit
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the source commit.' }

    git show "$($sourceCommit):.github/workflows/release.yml" "$($sourceCommit):.clc/release.json"
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the release workflow and consumer configuration.' }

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
        default { throw 'Select DEV or Production.' }
    }

    $tag = Read-Host "If the commit, workflow, configuration and pin match, enter the authorized $target tag to push"
    if ($tag -cnotmatch "$pattern\z") { throw "Invalid $target tag. Check the target, format and version bounds." }

    $tagRef = "refs/tags/$tag"
    $localTag = git for-each-ref --format='%(refname)' $tagRef
    if ($LASTEXITCODE -ne 0 -or $localTag) { throw 'Local tag check failed or the tag exists.' }

    $remoteTag = git ls-remote --refs origin $tagRef
    if ($LASTEXITCODE -ne 0 -or $remoteTag) { throw 'Remote tag check failed or the tag exists.' }

    git tag -- $tag $sourceCommit
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the tag.' }

    git push --no-follow-tags origin "$($tagRef):$tagRef"
    if ($LASTEXITCODE -ne 0) { throw 'Tag push failed. Inspect both refs before retrying.' }
}
```

After a successful push, [verify the release](#verify-the-release). Keep published tags fixed. Use a new authorized version if release bytes must change.

**Source unavailable?** For DEV, [fetch the missing commit](#missing-dev-commit). For Production, if history is too shallow to verify ancestry against the freshly fetched `origin/master`, deepen the clone or use a full clone. Restart the entire block.

### Missing DEV commit

**Only if the DEV commit is missing after the fetch**, fetch a branch (`refs/heads/<branch>`) or pull request head (`refs/pull/<number>/head`) on `origin` that contains it. Then restart [the guarded commands](#create-and-push-one-tag) with the same reviewed SHA. If the commit is only in another clone, have the source owner push it to a branch you can fetch from `origin`.

```powershell
$sourceRef = Read-Host 'Enter the full ref containing the approved DEV commit'
git fetch --no-tags -- origin $sourceRef
if ($LASTEXITCODE -ne 0) { throw 'Could not fetch the DEV source ref.' }
```
