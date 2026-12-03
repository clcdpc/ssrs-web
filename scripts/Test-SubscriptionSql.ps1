#Requires -Version 7.4
param(
    [string]$ResultsDirectory = (Join-Path $PSScriptRoot "../artifacts/subscription-sql/$([guid]::NewGuid().ToString('N'))"),
    [switch]$VerifyResultsOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Join-Path $PSScriptRoot '..'
$project = Join-Path $root 'tests/SsrsPortal.SubscriptionTests'
if (!$VerifyResultsOnly) {
    $ResultsDirectory = (New-Item -ItemType Directory -Path $ResultsDirectory).FullName
}
$failedSuites = @()

foreach ($suite in 'SqlSubscriptionTests', 'SqlSubscriptionStartupTests') {
    $class = "SsrsPortal.SubscriptionTests.$suite"
    $discoveryPath = Join-Path $ResultsDirectory "$suite.discovered.txt"
    $trxPath = Join-Path $ResultsDirectory "$suite.trx"
    $testExit = 0
    if (!$VerifyResultsOnly) {
        $arguments = @('test', $project, '-c', 'Release', '--no-build', '--nologo', '--filter', "FullyQualifiedName~$class.")
        $listing = dotnet @arguments --list-tests
        if ($LASTEXITCODE -ne 0) { throw "Discovery failed for $class. $listing" }
        # VSTest indents the name of each discovered case, including data rows.
        $listedCases = @($listing | ForEach-Object { if ($_ -cmatch '^    (\S.*)$') { $Matches[1] } })
        $listedCases | Set-Content -LiteralPath $discoveryPath
        if (!$listedCases.Count) { throw "No SQL cases discovered for $class. $listing" }

        dotnet @arguments --results-directory $ResultsDirectory --logger "trx;LogFileName=$suite.trx" -- MSTest.MapInconclusiveToFailed=true MSTest.TreatClassAndAssemblyCleanupWarningsAsErrors=true
        $testExit = $LASTEXITCODE
    }

    if (!(Test-Path -LiteralPath $discoveryPath -PathType Leaf) -or !(Test-Path -LiteralPath $trxPath -PathType Leaf)) {
        Write-Warning "$suite is missing its discovery file or TRX in $ResultsDirectory."
        $failedSuites += $suite
        continue
    }

    $discovered = @(Get-Content -LiteralPath $discoveryPath)
    if (!$discovered.Count) { throw "No SQL cases discovered for $class. See $discoveryPath." }

    $required = @(Get-Content -LiteralPath (Join-Path $project "$suite.required-cases.txt"))
    $discoveryDiff = @(Compare-Object $required $discovered -CaseSensitive)
    foreach ($difference in $discoveryDiff) {
        $label = if ($difference.SideIndicator -eq '<=') { 'Missing' } else { 'Unexpected' }
        Write-Warning "$label SQL case in ${suite}: $($difference.InputObject)"
    }

    $run = ([xml](Get-Content -Raw -LiteralPath $trxPath)).TestRun
    $counts = $run.ResultSummary.Counters
    $rows = @($run.Results.UnitTestResult)
    $classes = @($run.TestDefinitions.UnitTest.TestMethod.className | Sort-Object -Unique)
    $skipped = @($rows | Where-Object { $_.outcome -in 'NotExecuted', 'NotRunnable', 'Inconclusive' }).Count
    Write-Host "$suite discovered=$($discovered.Count) executed=$($counts.executed) passed=$($counts.passed) failed=$($counts.failed) skipped=$skipped"

    if ($discoveryDiff.Count -or $testExit -ne 0 -or $run.ResultSummary.outcome -cne 'Completed' -or
        [int]$counts.executed -ne $discovered.Count -or [int]$counts.passed -ne $discovered.Count -or
        [int]$counts.total -ne $discovered.Count -or [int]$counts.failed -ne 0 -or
        ($rows | Where-Object outcome -cne 'Passed') -or
        ($classes -join ',') -cne $class -or
        (Compare-Object $discovered @($rows.testName) -CaseSensitive)) {
        $failedSuites += $suite
    }
}
if ($failedSuites.Count) { throw "Required SQL coverage failed for $($failedSuites -join ', '). See $ResultsDirectory." }
