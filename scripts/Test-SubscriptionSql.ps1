#Requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = Join-Path $PSScriptRoot '..'
$project = Join-Path $root 'tests/SsrsPortal.SubscriptionTests'
$directory = New-Item -ItemType Directory -Path (Join-Path $root "artifacts/subscription-sql/$([guid]::NewGuid().ToString('N'))")
$failedSuites = @()

foreach ($suite in 'SqlSubscriptionTests', 'SqlSubscriptionStartupTests') {
    $class = "SsrsPortal.SubscriptionTests.$suite"
    $arguments = @('test', $project, '-c', 'Release', '--no-build', '--nologo', '--filter', "FullyQualifiedName~$class.")
    $listing = dotnet @arguments --list-tests
    if ($LASTEXITCODE -ne 0) { throw "Discovery failed for $class. $listing" }
    # VSTest lists each display name (including each data row) on an indented line.
    $discovered = @($listing | ForEach-Object { if ($_ -cmatch '^    (\S.*)$') { $Matches[1] } })
    $discovered | Set-Content -LiteralPath (Join-Path $directory "$suite.discovered.txt")
    if (!$discovered.Count) { throw "No SQL cases discovered for $class. $listing" }

    $required = @(Get-Content -LiteralPath (Join-Path $project "$suite.required-cases.txt"))
    $discoveryDiff = @(Compare-Object $required $discovered -CaseSensitive)
    foreach ($difference in $discoveryDiff) {
        $label = if ($difference.SideIndicator -eq '<=') { 'Missing' } else { 'Unexpected' }
        Write-Warning "$label SQL case in ${suite}: $($difference.InputObject)"
    }

    dotnet @arguments --results-directory $directory --logger "trx;LogFileName=$suite.trx" -- MSTest.MapInconclusiveToFailed=true MSTest.TreatClassAndAssemblyCleanupWarningsAsErrors=true
    $testExit = $LASTEXITCODE
    $trxPath = Join-Path $directory "$suite.trx"
    if (!(Test-Path -LiteralPath $trxPath)) {
        Write-Warning "$suite discovered=$($discovered.Count), no TRX produced (dotnet exit $testExit)."
        $failedSuites += $suite
        continue
    }
    $run = ([xml](Get-Content -Raw -LiteralPath $trxPath)).TestRun
    $counts = $run.ResultSummary.Counters
    $rows = @($run.Results.UnitTestResult)
    $classes = @($run.TestDefinitions.UnitTest.TestMethod.className | Sort-Object -Unique)
    $skipped = @($rows | Where-Object { $_.outcome -in 'NotExecuted', 'NotRunnable', 'Inconclusive' }).Count
    Write-Host "$suite discovered=$($discovered.Count) executed=$($counts.executed) passed=$($counts.passed) failed=$($counts.failed) skipped=$skipped"

    if ($discoveryDiff.Count -or $testExit -ne 0 -or $run.ResultSummary.outcome -cne 'Completed' -or
        [int]$counts.executed -ne $discovered.Count -or [int]$counts.passed -ne $discovered.Count -or
        ($rows | Where-Object outcome -cne 'Passed') -or
        ($classes -join ',') -cne $class -or
        (Compare-Object $discovered @($rows.testName) -CaseSensitive)) {
        $failedSuites += $suite
    }
}
if ($failedSuites.Count) { throw "Required SQL coverage failed for $($failedSuites -join ', '). See $directory." }
