#Requires -Version 7.6
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolkitRoot,
    [Parameter(Mandatory)][string] $OutputDirectory
)
. "$PSScriptRoot/Release.Common.ps1"
$PSNativeCommandUseErrorActionPreference = $true
$ToolkitRoot = (Resolve-Path -LiteralPath $ToolkitRoot).Path
$repository = $script:ReleaseRepositoryRoot
$configPath = Join-Path $repository '.clc/release.json'
$pin = (Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json).orchestration.sharedRevision
if ((git -C $ToolkitRoot rev-parse HEAD) -cne $pin) { throw 'Test toolkit revision differs from the consumer pin.' }
. (Join-Path $ToolkitRoot 'tools/release/Workflow.Common.ps1')
. (Join-Path $ToolkitRoot 'tools/release/Restore.Common.ps1')
. (Join-Path $ToolkitRoot 'tests/Fixtures/ReleaseHttp.ps1')
$config = Read-ClcConsumerConfiguration $configPath
Import-Module (Join-Path $ToolkitRoot 'src/Clc.Deployment/Clc.Deployment.psd1') -Force

$work = [IO.Path]::GetFullPath($OutputDirectory)
$null = New-Item -ItemType Directory -Path $work
$releaseLockPath = Join-Path $repository 'src/SsrsPortal/packages.release.lock.json'
$releaseLockBytes = [IO.File]::ReadAllBytes($releaseLockPath)
$releaseLock = Read-ReleaseJson $releaseLockBytes
$expectedDigest = (Get-FileHash -LiteralPath $releaseLockPath).Hash.ToLowerInvariant()
$companionLock = $releaseLock.dependencies['net10.0']['Clc.Deployment.AspNetCore']
$companion = "Clc.Deployment.AspNetCore/$($companionLock.resolved)"
$ordinary = Join-Path $work 'ordinary'
$sourceCommit = git -C $repository rev-parse --verify HEAD
$admin = Join-Path $work 'administrative-setup.zip'
$null = & "$PSScriptRoot/New-SubscriptionSetupArtifact.ps1" -OutputPath $admin -SourceCommit $sourceCommit
Push-Location $repository
try {
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $sdk = (& $dotnet --version).Trim()
    $project = Join-Path $repository 'src/SsrsPortal/SsrsPortal.csproj'
    $mockProject = Join-Path $repository 'src/SsrsPortal.Mock/SsrsPortal.Mock.csproj'
    $graphPath = Join-Path $work 'ordinary.dg.json'
    $properties = @('-p:RestoreLockedMode=true', '-p:RestoreForce=true')
    $ordinaryLockPath = Get-ClcRestoreLockPath $dotnet $sdk $project $graphPath $properties
    $mockSpec = [NuGet.ProjectModel.DependencyGraphSpec]::Load($graphPath).GetProjectSpec($mockProject)
    if ($ordinaryLockPath -cne (Join-Path $repository 'src/SsrsPortal/packages.lock.json') -or
        (Get-FileHash -LiteralPath $ordinaryLockPath).Hash -ieq $expectedDigest -or
        $null -eq $mockSpec -or [NuGet.ProjectModel.PackagesLockFileUtilities]::GetNuGetLockFilePath($mockSpec) -cne
            (Join-Path $repository 'src/SsrsPortal.Mock/packages.lock.json')) {
        throw 'The ordinary graph must retain distinct application and referenced project locks.'
    }
    & $dotnet restore $project @properties
    & $dotnet publish $project -c Release --no-restore --output $ordinary
} finally {
    Pop-Location
}

# Use the pinned upstream HTTP fixture to exercise real prequalified packaging offline.
function New-OfflinePackage($Tag, $Publish, $Digest, $Directory) {
    $originalToken = $env:GH_TOKEN
    $originalOutput = $env:GITHUB_OUTPUT
    $env:GH_TOKEN = 'fixture-token'
    $env:GITHUB_OUTPUT = "$Directory.outputs.txt"
    $fixtureHttp = [ClcReleaseTests.RecordingHandler]::new()
    function New-OfflineReleaseHttpClient { [Net.Http.HttpClient]::new($fixtureHttp, $false) }
    Set-Alias -Name New-SharedReleaseHttpClient -Value New-OfflineReleaseHttpClient
    try {
        foreach ($response in @(
            @{ protected = $true; commit = @{ sha = $sourceCommit } },
            @{ object = @{ type = 'commit'; sha = $sourceCommit } },
            @{ status = 'identical'; merge_base_commit = @{ sha = $sourceCommit } }
        )) {
            $fixtureHttp.Enqueue(200, $null, [Text.Encoding]::UTF8.GetBytes(($response | ConvertTo-Json -Compress)))
        }
        $result = & (Join-Path $ToolkitRoot 'tools/release/New-ClcApplicationPackage.ps1') `
            -ConfigurationPath $configPath -SourceRoot $repository -Reference $Tag -SourceCommit $sourceCommit `
            -SharedSourceCommit $pin -RunId 123 -RunAttempt 2 -QualifiedPublishRoot $Publish `
            -SdkVersion $sdk -ApplicationEntryPoint SsrsPortal.dll -DependencyLockSha256 $Digest -OutputDirectory $Directory
        $outputLines = Get-Content -LiteralPath $env:GITHUB_OUTPUT | Where-Object { $_ -cmatch '^(producer_run_|artifact_name=)' }
        $outputs = ConvertFrom-StringData ($outputLines -join "`n")
        if ($fixtureHttp.Responses.Count -ne 0 -or $outputs.producer_run_id -cne '123' -or
            $outputs.producer_run_attempt -cne '2' -or $outputs.artifact_name -cne "clc-package-$sourceCommit-123-2") {
            throw "The prequalified package did not expose the exact producer identity for $Tag."
        }
        return $result
    } finally {
        $fixtureHttp.Dispose()
        $env:GH_TOKEN = $originalToken
        $env:GITHUB_OUTPUT = $originalOutput
    }
}

foreach ($tag in @('v1.2.3-dev.1', 'v1.2.3', 'v1.2.3-beta.1', 'v1.2.3-rc.1')) {
    $identity = Get-ClcApplicationTag $tag
    $route = Get-ClcDeploymentRoute $config @{ identity = $identity }
    $publish = Join-Path $work $identity.releaseId
    $digest = & "$PSScriptRoot/Publish-QualifiedPortal.ps1" -ToolkitRoot $ToolkitRoot -Tag $tag -SourceCommit $sourceCommit `
        -PublishDirectory $publish -OrdinaryPublishDirectory $ordinary
    & "$PSScriptRoot/Test-SubscriptionPublish.ps1" -PublishDirectory $publish -AdministrationArchive $admin -ExpectedSourceCommit $sourceCommit
    $packageDirectory = Join-Path $work "$($identity.releaseId)-package"
    $package = New-OfflinePackage $tag $publish $digest $packageDirectory
    $archive = $package.archivePath
    $source = @{ identity = @{ repository = $config.repository; sourceCommit = $sourceCommit; releaseId = $identity.releaseId; channel = $identity.channel } }
    $producer = @{ workflowPath = $config.producer.workflowPath; runId = 123; runAttempt = 2; buildJob = $config.producer.job }
    $inspection = Get-ClcVerifiedPackage $config $source $producer $archive
    if (-not $inspection.integrityVerified -or $inspection.packageContractVersion -ne 4 -or
        $inspection.applicationId -cne $config.applicationId -or $inspection.sourceCommit -cne $sourceCommit -or
        $inspection.releaseId -cne $identity.releaseId -or $inspection.targetId -cne $route.targetId) {
        throw "Package identity disagrees with the release route for $tag."
    }
    if ($tag -ceq 'v1.2.3-dev.1') {
        $validationDisabled = Read-ClcConsumerConfiguration $configPath
        $validationDisabled.validateConfiguration = $false
        try {
            $null = Get-ClcVerifiedPackage $validationDisabled $source $producer $archive
            throw 'Publication accepted a package with a different validation opt-in.'
        } catch {
            if ($_.Exception.Message -cne 'Package validateConfiguration differs from the protected consumer configuration.') { throw }
        }
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName.StartsWith('application/', [StringComparison]::Ordinal)) {
                Assert-PortalContentName $entry.FullName.Substring('application/'.Length)
            }
        }
        $manifest = Read-ReleaseJson (Read-ReleaseEntry ($zip.GetEntry('manifest.json')))
        if ($manifest.build.workflowPath -cne $config.producer.workflowPath -or $manifest.build.job -cne $config.producer.job -or
            $manifest.build.dependencyLockSha256 -cne $expectedDigest -or $manifest.build.sdkVersion -cne $sdk -or
            $manifest.validateConfiguration -ne $true -or $manifest.entryPoint -cne 'SsrsPortal.dll' -or
            $manifest.readinessContractVersion -ne 2 -or $manifest.builder.sourceCommit -cne $pin -or
            $manifest.builder.version -cne $package.builderVersion) {
            throw "Release provenance or application protocol disagrees with the consumer contract for $tag."
        }
        $runtime = Read-ReleaseJson (Read-ReleaseEntry ($zip.GetEntry('application/SsrsPortal.runtimeconfig.json')))
        foreach ($switch in @('EnableMultiSubnetFailoverByDefault', 'UseOverallConnectTimeoutForPoolWait')) {
            $value = $runtime.runtimeOptions.configProperties["Switch.Microsoft.Data.SqlClient.$switch"]
            if ($value -isnot [bool] -or $value) {
                throw "Package for $tag changed the SqlClient networking policy for $switch."
            }
        }
        $sniHash = Get-ReleaseBytesHash (Read-ReleaseEntry ($zip.GetEntry('application/Microsoft.Data.SqlClient.SNI.dll')))
        $notice = [Text.Encoding]::UTF8.GetString((Read-ReleaseEntry ($zip.GetEntry('application/THIRD-PARTY-NOTICES.md'))))
        if (-not $notice.Contains(('`Microsoft.Data.SqlClient.SNI.dll` (SHA-256 {0})' -f $sniHash))) {
            throw "The SNI notice for $tag does not match the packaged native DLL."
        }
        $dependencies = Read-ReleaseJson (Read-ReleaseEntry ($zip.GetEntry('application/SsrsPortal.deps.json')))
        $library = $dependencies.libraries[$companion]
        if ($null -eq $library -or $library.sha512 -cne "sha512-$($companionLock.contentHash)") {
            throw "Package for $tag does not contain the locked companion dependency $companion."
        }
        $assets = Read-ReleaseJson ([IO.File]::ReadAllBytes((Join-Path $repository 'src/SsrsPortal/obj/project.assets.json')))
        $restoredDll = Join-Path $assets.project.restore.packagesPath $assets.libraries[$companion].path 'lib/net10.0/Clc.Deployment.AspNetCore.dll'
        $entry = $zip.GetEntry('application/Clc.Deployment.AspNetCore.dll')
        if ((Get-ReleaseBytesHash (Read-ReleaseEntry $entry)) -cne (Get-ReleaseHash $restoredDll)) {
            throw "Packaged companion DLL for $tag differs from the restored NuGet package."
        }
    } finally {
        $zip.Dispose()
    }
    Write-Output "$tag verified release dependency lock SHA-256 $expectedDigest."
}

# A disposable source layout keeps failure fixtures separate from the checked-in locks.
$fixture = Join-Path $work 'invalid-lock'
foreach ($name in @('global.json', 'Directory.Build.props', '.clc/release.json', 'src/SsrsPortal/SsrsPortal.csproj',
    'src/SsrsPortal/packages.lock.json', 'scripts/release/Publish-QualifiedPortal.ps1', 'scripts/release/Release.Common.ps1')) {
    $destination = Join-Path $fixture $name
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
    Copy-Item -LiteralPath (Join-Path $repository $name) -Destination $destination
}
$fixtureLock = Join-Path $fixture 'src/SsrsPortal/packages.release.lock.json'
$fixturePublish = Join-Path $fixture 'publish'
foreach ($case in @('Missing', 'Modified')) {
    if ($case -ceq 'Modified') {
        $companionLock.requested = '[0.1.0-beta.9, 0.1.0-beta.9]'
        $releaseLock | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $fixtureLock -Encoding utf8NoBOM
    }
    $failure = $null
    try {
        $null = & (Join-Path $fixture 'scripts/release/Publish-QualifiedPortal.ps1') -ToolkitRoot $ToolkitRoot `
            -Tag 'v1.2.3-dev.1' -SourceCommit $sourceCommit -PublishDirectory $fixturePublish -OrdinaryPublishDirectory $ordinary
    } catch {
        $failure = $_
    }
    if ($null -eq $failure -or [IO.Directory]::Exists($fixturePublish) -or
        ($case -ceq 'Missing' -and $failure.ScriptStackTrace -cnotmatch 'Get-ClcDependencyLockSha256\.ps1') -or
        ($case -ceq 'Modified' -and $failure.Exception -isnot [Management.Automation.NativeCommandExitException])) {
        throw "$case release dependency lock must fail qualification before publish. $failure"
    }
}
Write-Output 'Real SSRS publish output, exact toolkit package contract, tag identity and content isolation verified for DEV, Production, Beta and RC.'
