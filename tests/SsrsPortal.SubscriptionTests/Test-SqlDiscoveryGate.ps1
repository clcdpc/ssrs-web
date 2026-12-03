#Requires -Version 7.4
$ErrorActionPreference = 'Stop'
$scratch = [IO.Directory]::CreateTempSubdirectory('ssrs-sql-discovery-')
try {
    $project = New-Item -ItemType Directory -Path (Join-Path $scratch.FullName 'tests/SsrsPortal.SubscriptionTests') -Force
    $scripts = New-Item -ItemType Directory -Path (Join-Path $scratch.FullName 'scripts')
    $gate = Join-Path $scripts.FullName 'Test-SubscriptionSql.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../scripts/Test-SubscriptionSql.ps1') -Destination $gate

    $suites = 'SqlSubscriptionTests', 'SqlSubscriptionStartupTests'
    $caseNames = 'WithRows (1)', 'WithRows (2)'
    foreach ($suite in $suites) {
        $caseNames | Set-Content -LiteralPath (Join-Path $project.FullName "$suite.required-cases.txt")
    }

    $duplicateSuite = ''
    $verifying = $false
    function dotnet {
        if ($verifying) { throw 'Evidence verification must not rerun dotnet.' }
        Set-Variable -Name LASTEXITCODE -Scope 1 -Value 0
        if ($args -contains '--list-tests') {
            'The following Tests are available:'
            $caseNames | ForEach-Object { "    $_" }
            return
        }

        $directory = $args[[Array]::IndexOf($args, '--results-directory') + 1]
        $logger = $args[[Array]::IndexOf($args, '--logger') + 1]
        $filename = $logger.Substring('trx;LogFileName='.Length)
        $suite = [IO.Path]::GetFileNameWithoutExtension($filename)
        $resultNames = if ($suite -ceq $duplicateSuite) { $caseNames[0], $caseNames[0] } else { $caseNames }
        $rows = $resultNames | ForEach-Object { '    <UnitTestResult testName="{0}" outcome="Passed" />' -f $_ }
        $count = $resultNames.Count
        @"
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
$($rows -join [Environment]::NewLine)
  </Results>
  <TestDefinitions>
    <UnitTest><TestMethod className="SsrsPortal.SubscriptionTests.$suite" /></UnitTest>
  </TestDefinitions>
  <ResultSummary outcome="Completed">
    <Counters total="$count" executed="$count" passed="$count" failed="0" />
  </ResultSummary>
</TestRun>
"@ | Set-Content -LiteralPath (Join-Path $directory $filename)
    }

    function Assert-CoverageRejected([string]$suite, [string]$scenario, [scriptblock]$check = { & $gate }) {
        try {
            & $check
        } catch {
            if ($_.Exception.Message -cnotlike "Required SQL coverage failed for $suite. See *") { throw }
            Write-Host "SQL gate rejected $scenario for $suite."
            return
        }
        throw "SQL gate accepted $scenario for $suite."
    }

    $results = Join-Path $scratch.FullName 'verified-results'
    & $gate -ResultsDirectory $results
    $verifying = $true
    $checkResults = { & $gate -ResultsDirectory $results -VerifyResultsOnly }
    & $checkResults
    Remove-Item -LiteralPath (Join-Path $results 'SqlSubscriptionStartupTests.trx')
    Assert-CoverageRejected 'SqlSubscriptionStartupTests' 'missing startup TRX evidence' $checkResults
    $verifying = $false
    foreach ($suite in $suites) {
        $manifest = Join-Path $project.FullName "$suite.required-cases.txt"
        Add-Content -LiteralPath $manifest -Value 'WithRows (3)'
        Assert-CoverageRejected $suite 'a missing required row'
        $caseNames | Set-Content -LiteralPath $manifest
    }
    foreach ($duplicateSuite in $suites) {
        Assert-CoverageRejected $duplicateSuite 'a duplicate passing result at unchanged counts'
    }
} finally {
    $scratch.Delete($true)
}
