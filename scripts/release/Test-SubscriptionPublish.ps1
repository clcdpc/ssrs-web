#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PublishDirectory,
    [Parameter(Mandatory)][string] $AdministrationArchive,
    [Parameter(Mandatory)][string] $ExpectedSourceCommit
)
. "$PSScriptRoot/Release.Common.ps1"
$publishRoot = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
foreach ($file in Get-ChildItem -LiteralPath $publishRoot -Recurse -File) {
    $relative = [IO.Path]::GetRelativePath($publishRoot, $file.FullName).Replace('\', '/')
    if ($file.Extension -imatch '^\.(ps1|sql)$' -or $relative -imatch '(^|/)(Database|Operations)/') { Stop-Release 'Release.AdministrationInApplication' }
}
$commit = Resolve-SetupCommit $ExpectedSourceCommit
$payload = Get-SetupPayload $commit
$zip=[IO.Compression.ZipFile]::OpenRead((Assert-ReleasePath ([IO.Path]::GetFullPath($AdministrationArchive))))
try {
    $manifest=Read-ReleaseJson (Read-ReleaseEntry ($zip.GetEntry('setup-manifest.json')) 4194304)
    if ($manifest.sourceRepository -isnot [string] -or -not [string]::Equals($manifest.sourceRepository, 'clcdpc/ssrs-web', [StringComparison]::Ordinal) -or
        $manifest.sourceCommit -isnot [string] -or -not [string]::Equals($manifest.sourceCommit, $commit, [StringComparison]::Ordinal) -or
        $manifest.recordKind -cne 'ssrs-web-administrative-setup' -or $manifest.schemaVersion -ne 1 -or $manifest.automaticExecution -isnot [bool] -or $manifest.automaticExecution -or
        $manifest.deploymentApproval -isnot [bool] -or $manifest.deploymentApproval -or $manifest.files.Count -ne $payload.Count -or $zip.Entries.Count -ne $payload.Count+1 -or
        (Get-ReleaseInventoryHash $manifest.files) -cne $manifest.inventorySha256) { Stop-Release 'Release.AdministrationManifestMismatch' }
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $zip.Entries) { Assert-ReleaseName $entry.FullName; if (-not $seen.Add($entry.FullName)) { Stop-Release 'Release.AdministrationInventoryMismatch' } }
    foreach ($name in $payload.Keys) {
        $record=@($manifest.files | Where-Object path -CEQ $name)
        $entry=$zip.GetEntry($name)
        if ($record.Count -ne 1 -or $null -eq $entry) { Stop-Release 'Release.AdministrationInventoryMismatch' }
        $bytes=Read-ReleaseEntry $entry
        if ($bytes.Length -ne $record[0].length -or (Get-ReleaseBytesHash $bytes) -cne $record[0].sha256 -or (Get-ReleaseBytesHash $payload[$name]) -cne $record[0].sha256) { Stop-Release 'Release.AdministrationBytesMismatch' }
    }
} finally { $zip.Dispose() }
Write-Output 'Application excludes administrative tooling; separate setup archive exactly matches SQL, PowerShell, project notices and upstream license source bytes.'
