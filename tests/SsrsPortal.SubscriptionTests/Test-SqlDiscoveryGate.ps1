#Requires -Version 7.4
$ErrorActionPreference = 'Stop'
$scratch = [IO.Directory]::CreateTempSubdirectory('ssrs-sql-discovery-')
try {
    $project = New-Item -ItemType Directory -Path (Join-Path $scratch.FullName 'tests/SsrsPortal.SubscriptionTests') -Force
    $scripts = New-Item -ItemType Directory -Path (Join-Path $scratch.FullName 'scripts')
    $gate = Join-Path $scripts.FullName 'Test-SubscriptionSql.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../scripts/Test-SubscriptionSql.ps1') -Destination $gate

    $discoveredCase = 'WithRows (1)'
    $storeCases = Join-Path $project.FullName 'SqlSubscriptionTests.required-cases.txt'
    $discoveredCase | Set-Content -LiteralPath $storeCases, (Join-Path $project.FullName 'SqlSubscriptionStartupTests.required-cases.txt')

    # Both VSTest commands succeed and the TRX contains a pass for every discovered case.
    function dotnet {
        Set-Variable -Name LASTEXITCODE -Scope 1 -Value 0
        if ($args -contains '--list-tests') {
            'The following Tests are available:'
            "    $discoveredCase"
            return
        }

        $directory = $args[[Array]::IndexOf($args, '--results-directory') + 1]
        $logger = $args[[Array]::IndexOf($args, '--logger') + 1]
        $filename = $logger.Substring('trx;LogFileName='.Length)
        $suite = [IO.Path]::GetFileNameWithoutExtension($filename)
        @"
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testName="$discoveredCase" outcome="Passed" />
  </Results>
  <TestDefinitions>
    <UnitTest><TestMethod className="SsrsPortal.SubscriptionTests.$suite" /></UnitTest>
  </TestDefinitions>
  <ResultSummary outcome="Completed">
    <Counters total="1" executed="1" passed="1" failed="0" />
  </ResultSummary>
</TestRun>
"@ | Set-Content -LiteralPath (Join-Path $directory $filename)
    }

    & $gate
    Add-Content -LiteralPath $storeCases -Value 'WithRows (2)'
    try {
        & $gate
    } catch {
        if ($_.Exception.Message -cnotlike 'Required SQL coverage failed for SqlSubscriptionTests. See *') { throw }
        Write-Host 'SQL discovery gate rejected the missing required row after every discovered case passed.'
        return
    }
    throw 'SQL discovery gate accepted a missing required row.'
} finally {
    $scratch.Delete($true)
}
