#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolkitRoot,
    [Parameter(Mandatory)][string] $ToolsRoot,
    [Parameter(Mandatory)][string] $AdministrationArchive,
    [Parameter(Mandatory)][string] $Tag,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string] $SourceCommit,
    [Parameter(Mandatory)][string] $PublishDirectory,
    [Parameter(Mandatory)][string] $OrdinaryPublishDirectory
)
. "$PSScriptRoot/Release.Common.ps1"
$PSNativeCommandUseErrorActionPreference = $true
$repository = $script:ReleaseRepositoryRoot
$toolkitRelease = Join-Path (Resolve-Path -LiteralPath $ToolkitRoot).Path 'tools/release'
. (Join-Path $toolkitRelease 'Workflow.Common.ps1')
. (Join-Path $toolkitRelease 'Restore.Common.ps1')
$config = Read-ClcConsumerConfiguration (Join-Path $repository '.clc/release.json')
$identity = Get-ClcApplicationTag $Tag
$route = Get-ClcDeploymentRoute $config @{ identity = $identity }
$targetId = [string]$route.targetId
$publishRoot = [IO.Path]::GetFullPath($PublishDirectory)
if ([IO.Path]::Exists($publishRoot)) { throw 'The qualified publish directory must be new.' }
Assert-OrdinaryPublishShutdownTimeLimit (Resolve-Path -LiteralPath $OrdinaryPublishDirectory).Path

$project = Join-Path $repository 'src/SsrsPortal/SsrsPortal.csproj'
Push-Location $repository
try {
    $sdk = (Get-Content -LiteralPath global.json -Raw | ConvertFrom-Json).sdk.version
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $observedSdk = (& $dotnet --version).Trim()
    if ($observedSdk -cne $sdk) { throw "The selected SDK $observedSdk differs from the exact version $sdk in global.json." }
    $properties = @(
        '-p:Configuration=Release'
        '-p:RuntimeIdentifier=win-x64'
        '-p:SelfContained=false'
        '-p:UseAppHost=false'
        '-p:ClcIdentityKind=Release'
        "-p:ClcExpectedApplicationId=$($config.applicationId)"
        "-p:ClcReleaseId=$($identity.releaseId)"
        "-p:ClcSourceCommit=$SourceCommit"
        "-p:ClcReleaseTag=$Tag"
        "-p:ClcTargetId=$targetId"
    )
    $restoreProperties = @('-p:RestoreLockedMode=true', '-p:RestoreForce=true') + $properties
    $selectedLock = Get-ClcRestoreLockPath $dotnet $sdk $project "$publishRoot.dg.json" $restoreProperties
    $relativeLock = [IO.Path]::GetRelativePath($repository, $selectedLock).Replace('\', '/')
    if ($relativeLock -cne 'src/SsrsPortal/packages.release.lock.json') {
        throw "Release restore selected an unexpected dependency lock: $relativeLock"
    }
    $captureLock = Join-Path $toolkitRelease 'Get-ClcDependencyLockSha256.ps1'
    $lockSha256 = & $captureLock -SourceRoot $repository -RelativePath $relativeLock
    & $dotnet restore $project @restoreProperties | Out-Host
    if ((& $captureLock -SourceRoot $repository -RelativePath $relativeLock) -cne $lockSha256) {
        throw 'The release dependency lock changed during restore.'
    }
    $assets = & $dotnet msbuild $project -nologo -getProperty:ProjectAssetsFile @restoreProperties
    # NuGet assemblies from different versions can have identical timestamps and lengths.
    & $dotnet publish $project --no-restore -p:SkipCopyUnchangedFiles=false -p:DebugType=None -p:DebugSymbols=false @properties --output $publishRoot | Out-Host
} finally {
    Pop-Location
}
$assemblyPath = Join-Path $publishRoot 'SsrsPortal.dll'
$metadata = Get-ClcEmbeddedMetadata $assemblyPath
Assert-ClcCompiledApplicationIdentity $metadata $config.applicationId $identity.releaseId $SourceCommit
# The toolkit also supports unbound releases. SSRS Web requires the compiled pair on every route.
if ($metadata['Clc.ReleaseTag'] -cne $Tag -or $metadata['Clc.TargetId'] -cne $targetId) {
    throw 'The compiled SSRS release tag or target differs from the authorized package.'
}
& "$PSScriptRoot/Export-ThirdPartyNotices.ps1" -PublishDirectory $publishRoot | Out-Host
Assert-PortalPublish $publishRoot
& "$PSScriptRoot/Test-SubscriptionPublish.ps1" -PublishDirectory $publishRoot -AdministrationArchive $AdministrationArchive -ExpectedSourceCommit $SourceCommit | Out-Host

# Verify the final publish while the qualifying restore and its package cache are still available.
& "$toolkitRelease/Test-ClcApplicationIntegration.ps1" -SourceRoot $repository -Repository $config.repository `
    -OutputDirectory "$publishRoot.verification" -ToolsRoot $ToolsRoot -QualifiedPublishRoot $publishRoot -Reference $Tag `
    -DotnetPath $dotnet -SdkVersion $sdk -ApplicationEntryPoint SsrsPortal.dll `
    -DependencyLockPath $relativeLock -DependencyLockSha256 $lockSha256 -ProjectAssetsPath $assets | Out-Host
$lockSha256
