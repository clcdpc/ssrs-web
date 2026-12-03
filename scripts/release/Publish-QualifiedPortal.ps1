#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolkitRoot,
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
    & $dotnet publish $project --no-restore -p:DebugType=None -p:DebugSymbols=false @properties --output $publishRoot | Out-Host
} finally {
    Pop-Location
}
$metadata = Get-ClcEmbeddedMetadata (Join-Path $publishRoot 'SsrsPortal.dll')
Assert-ClcCompiledApplicationIdentity $metadata $config.applicationId $identity.releaseId $SourceCommit
if (@($metadata.Keys | Where-Object { $_.StartsWith('Clc.', [StringComparison]::Ordinal) }).Count -ne 6 -or
    $metadata['Clc.ReleaseTag'] -cne $Tag -or $metadata['Clc.TargetId'] -cne $targetId) {
    throw 'The compiled SSRS release tag or target does not match the authorized package.'
}
& "$PSScriptRoot/Export-ThirdPartyNotices.ps1" -PublishDirectory $publishRoot | Out-Host
Assert-PortalPublish $publishRoot
$lockSha256
