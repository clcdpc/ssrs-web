# Contributor verification

Start with [restore, build, tests and synthetic browser setup](../README.md#verification). The checks below reproduce the remaining parts of [CI](../.github/workflows/verify.yml). Use the [live gates](operations/README.md#live-gate-checklist) separately for a commissioned deployment.

If NuGet reports a content hash mismatch, preserve the lock files. In a fresh PowerShell session at the repository root, repeat the locked restore with an unused cache and no HTTP cache. Keep the same session for the build and subsequent checks. If the mismatch persists, stop and investigate the package source and lock provenance.

```powershell
$env:NUGET_PACKAGES = Join-Path $PWD "artifacts/nuget-$([guid]::NewGuid().ToString('N'))"
dotnet restore SsrsPortal.slnx --locked-mode --no-http-cache
```

## Packaging and repository checks

Use the Release build from the [README](../README.md#verification), Git and Python 3. Run in PowerShell at the repository root. Stop on any failure. Use a clean publish directory and an unused ZIP path. The setup script creates a new archive and reads the committed source directly from Git. For release provisioning, work at the approved commit and compare `$sourceCommit` with the approved full SHA before generating the archive.

```powershell
dotnet publish src/SsrsPortal/SsrsPortal.csproj -c Release --no-build --no-restore -o artifacts/publish
pwsh -NoProfile -File ./scripts/release/Export-ThirdPartyNotices.ps1 -PublishDirectory artifacts/publish
$sourceCommit = git rev-parse HEAD # For a release rebuild, use the reviewed tag commit.
pwsh -NoProfile -File ./scripts/release/New-SubscriptionSetupArtifact.ps1 -OutputPath "$PWD/artifacts/administrative-setup.zip" -SourceCommit $sourceCommit
pwsh -NoProfile -File ./scripts/release/Test-SubscriptionPublish.ps1 -PublishDirectory artifacts/publish -AdministrationArchive "$PWD/artifacts/administrative-setup.zip" -ExpectedSourceCommit $sourceCommit
python tests/release/test_setup_archive.py
dotnet list SsrsPortal.slnx package --vulnerable --include-transitive
npm audit --audit-level=low
node --test scripts/check-generated-artifacts.test.cjs
node scripts/check-generated-artifacts.cjs
git diff --check
```

## CI and browser coverage

Keep generated screenshots, logs, builds, and downloads under ignored `artifacts/`. [CI](../.github/workflows/verify.yml) runs on PR updates and cancels superseded runs. Ordinary CI uses GitHub-hosted `ubuntu-latest` for Linux/browser checks and GitHub-hosted Windows for compatibility checks, admitting only trusted same-repository pull requests. After Chromium setup succeeds, each independent browser suite runs even if an earlier suite fails. The hosted Windows job checks the consumer contract, release packaging, deployment compatibility and workflow syntax against the pinned toolkit. See [Windows toolkit compatibility](#windows-toolkit-compatibility) for workflow syntax checks.

To exercise the additional suites locally after browser setup, use a fresh PowerShell session. Expect each command to exit successfully. For Linux, install Chromium with `--with-deps` as in CI.

```powershell
try {
    foreach ($suite in 'report-links', 'subscriptions') {
        $env:PORTAL_BROWSER_SUITE = $suite
        pwsh -NoProfile -File ./scripts/Test-Portal.ps1
        if ($LASTEXITCODE -ne 0) { throw "Browser suite failed ($suite)." }
    }
} finally {
    Remove-Item Env:PORTAL_BROWSER_SUITE -ErrorAction SilentlyContinue
}
dotnet run --project tests/SsrsPortal.BrowserChecks -c Release --no-build -- .
```

## Subscription SQL coverage

Windows CI also starts a private SQL Server Express LocalDB instance with the runner's Windows identity. Both subscription SQL suites create GUID-named fixture databases. Discovery must match each suite's checked-in `*.required-cases.txt` list, including data rows, and each discovered case must pass in the TRX results. A separate CI step verifies both suites' output for the current run before artifact upload. The fixtures use the default MSTest method and data-row names. Update the corresponding list when intentionally adding, renaming, or removing cases. After the Release build, use PowerShell 7.4+ to run `./scripts/Test-SubscriptionSql.ps1` to require the same coverage against a local default SQL Server where your Windows account is a SQL sysadmin. Ordinary `dotnet test` reports unavailable SQL fixtures as inconclusive.

## Windows toolkit compatibility

From the repository root use Git for Windows with Git Bash and stable x64 PowerShell 7.6.6 or later within 7.x. Supply a trusted checkout of the pinned toolkit. Use the verified tool installer and writable NTFS scratch for packaging and Pester temporary files. [Consumer configuration](../.clc/release.json) · [Test tool installer](../scripts/release/Initialize-ToolkitTestTools.ps1)

The compatibility suite includes the upstream commissioning wrapper, host preflight, IIS lifecycle and archive regressions. Native IIS preflight requires an elevated Windows Server 2022 PowerShell session with IIS and the supported .NET 10 Hosting Bundle. Record unavailable native checks as **NOT RUN**. The beta.20 foundation job ran its disposable Windows IIS qualification. [Upstream qualification](https://github.com/clcdpc/clc-deployment/actions/runs/48856815787/job/150236700749)

The native ProgramData/DPAPI entry-point cases require isolated GitHub-hosted Windows. Report local skips as inconclusive. Use the same single `concurrency.queue` exception as CI with the pinned actionlint.

```powershell
$ErrorActionPreference = 'Stop'
$toolkit = Read-Host 'Absolute path to the verified toolkit checkout'
$pin = (Get-Content -Raw .clc/release.json | ConvertFrom-Json).orchestration.sharedRevision
if ((git -C $toolkit rev-parse HEAD) -cne $pin) { throw 'Check toolkit revision.' }
$tools = Join-Path $PWD "artifacts/tools-$([guid]::NewGuid().ToString('N'))"
./scripts/release/Initialize-ToolkitTestTools.ps1 -ToolkitRoot $toolkit -Destination $tools
$pesterManifest = Join-Path $tools 'pester/Pester.psd1'
$queueDiagnostic = '^unexpected key "queue" for "concurrency" section\. expected one of "cancel-in-progress", "group"$'
& "$tools/actionlint/actionlint.exe" -ignore $queueDiagnostic
if ($LASTEXITCODE -ne 0) { throw 'Actionlint failed.' }
. (Join-Path $toolkit 'tools/HostedScratch.ps1')
$originalTemp = $env:TEMP
$originalTmp = $env:TMP
$scratch = New-ClcHostedScratchDirectory
try {
    $env:TEMP = $scratch
    $env:TMP = $scratch
    ./scripts/release/Test-ConsumerDeployment.ps1 -ToolkitRoot $toolkit -PesterManifest $pesterManifest
    pwsh -NoProfile -File ./scripts/release/Test-QualifiedPackage.ps1 -ToolkitRoot $toolkit -OutputDirectory (Join-Path $scratch 'qualification')
    if ($LASTEXITCODE -ne 0) { throw "Package qualification exited with code $LASTEXITCODE." }
    Write-Output "Finished qualification in $scratch"
} catch {
    Write-Warning "Qualification scratch directory: $scratch"
    throw
} finally {
    $env:TEMP = $originalTemp
    $env:TMP = $originalTmp
}
```

Inspect the reported scratch directory and remove only that run's generated files after review. See the [release contract](behavior/deployment.md) for the checks on tagged output.
