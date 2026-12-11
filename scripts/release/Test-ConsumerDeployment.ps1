#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolkitRoot,
    [string] $PesterManifest
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$ToolkitRoot = (Resolve-Path -LiteralPath $ToolkitRoot).Path

function Assert-Contract([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

$configPath = Join-Path $repository '.clc/release.json'
$pin = (Get-Content -Raw -LiteralPath $configPath | ConvertFrom-Json).orchestration.sharedRevision
Assert-Contract ($pin -ceq '35c62247da6891725c725f77006d361710212182') 'Use the released beta.20 toolkit commit.'
$head = git -C $ToolkitRoot rev-parse HEAD
Assert-Contract ($LASTEXITCODE -eq 0 -and $head -ceq $pin) 'The toolkit checkout must match the orchestration pin.'
. (Join-Path $ToolkitRoot 'tools/release/Workflow.Common.ps1')
$config = Read-ClcConsumerConfiguration $configPath
Assert-Contract ($config.contractVersion -eq 4 -and $config.requiredToolkitContractVersion -eq 4 -and $config.validateConfiguration -eq $true -and
    $config.applicationId -ceq 'ssrs-web' -and $config.repository -ceq 'clcdpc/ssrs-web' -and
    $config.integrationBranch -ceq 'master' -and $config.devRuntimeEnvironment -ceq 'Production') 'Wrong consumer application or contract.'
Assert-Contract ($config.producer.workflowPath -ceq '.github/workflows/release.yml' -and $config.producer.job -ceq 'package' -and
    -not $config.producer.Contains('jobName')) 'Wrong producer identity.'
Assert-Contract ($config.Contains('commissioning') -and $config.commissioning.ancmShutdownSeconds -eq 60 -and
    $config.commissioning.lockAncmShutdown -and $config.commissioning.poolShutdownSeconds -eq 90 -and
    $config.commissioning.poolIdleSeconds -eq 0 -and $config.commissioning.poolStartMode -ceq 'AlwaysRunning' -and
    $config.commissioning.preloadEnabled -and $config.commissioning.applicationInitializationEnabled) 'Wrong SSRS Web commissioning defaults.'
[xml]$project = Get-Content -Raw -LiteralPath (Join-Path $repository 'src/SsrsPortal/SsrsPortal.csproj')
$companion = $project.SelectNodes("/Project/ItemGroup/PackageReference[@Include='Clc.Deployment.AspNetCore']")
$companionVersion = '0.1.0-beta.20'
$companionHash = '6pfMYwJzq0iL0qG/rFHnPOXbbS5J6IQfKqq9SuLtz7yIOyHpkOU8JMKJaQExWV2zVHCc2/dldgSdwLa5WnkY9w=='
Assert-Contract ($companion.Count -eq 1 -and $companion[0].Version -ceq "[$companionVersion]") "Pin the exact $companionVersion companion package."
foreach ($lockPath in @(
    'src/SsrsPortal/packages.lock.json'
    'src/SsrsPortal/packages.release.lock.json'
    'tests/SsrsPortal.BrowserChecks/packages.lock.json'
    'tests/SsrsPortal.SubscriptionTests/packages.lock.json'
    'tests/SsrsPortal.Tests/packages.lock.json'
)) {
    $lock = Get-Content -Raw -LiteralPath (Join-Path $repository $lockPath) | ConvertFrom-Json -AsHashtable
    $package = $lock.dependencies['net10.0']['Clc.Deployment.AspNetCore']
    Assert-Contract ($null -ne $package -and $package.resolved -ceq $companionVersion -and
        $package.contentHash -ceq $companionHash) "$lockPath must resolve the official $companionVersion companion package."
}

$release = Get-Content -Raw -LiteralPath (Join-Path $repository $config.producer.workflowPath)
$init = (Get-Content -Raw -LiteralPath (Join-Path $repository '.github/workflows/initialize-deployment.yml')) -replace '\r\n', [char]10
$verify = Get-Content -Raw -LiteralPath (Join-Path $repository '.github/workflows/verify.yml')
$sharedWorkflows = @([regex]::Matches($release, '(?m)^    uses: (clcdpc/clc-deployment/[^\s]+)\s*$') | ForEach-Object { $_.Groups[1].Value })
Assert-Contract ($sharedWorkflows.Count -eq 1 -and
    $sharedWorkflows[0] -ceq "clcdpc/clc-deployment/.github/workflows/application-release.yml@$pin") 'Use the combined shared workflow at the orchestration pin.'
foreach ($workflow in @($release, $init, $verify)) {
    $checkout = [regex]::Matches($workflow, '(?m)^          repository: clcdpc/clc-deployment\r?\n          ref: ([^\s]+)\s*$')
    Assert-Contract ($checkout.Count -eq 1 -and $checkout[0].Groups[1].Value -ceq $pin) 'An upstream checkout pin differs.'
    Assert-Contract ($workflow -cnotmatch 'workflow_run|HostEnrollment|StandingAuthorization|ReleaseApproval|toolkit\.lock|TOOLKIT_READ_TOKEN') 'Obsolete deployment path in workflow.'
}
foreach ($workflow in @($release, $verify)) {
    Assert-Contract ($workflow.Contains('./artifacts/clc-deployment/tools/HostedScratch.ps1') -and
        $workflow -cmatch '\bNew-ClcHostedScratchDirectory\b') 'Hosted native packaging must use the pinned NTFS scratch selector.'
}
$qualifiedScript = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Test-QualifiedPackage.ps1')
foreach ($source in @($release, $init, $verify, $qualifiedScript)) {
    Assert-Contract ($source -cnotmatch 'src[/\\]Clc\.Deployment[/\\]Private[/\\]') 'Consumers must use upstream entry points without private imports.'
}
Assert-Contract ($release -cmatch "(?m)^  push:\r?\n    tags: \['v\*'\]" -and $release -cmatch '(?m)^  package:' -and
    $release -cmatch '(?m)^    needs: package\s*$' -and $release -cnotmatch '(?m)^  deployment:' -and
    $release -cmatch 'New-ClcApplicationPackage\.ps1' -and $release -cmatch '-QualifiedPublishRoot' -and
    $release -cmatch '-ApplicationEntryPoint SsrsPortal\.dll' -and $release -cmatch 'steps.package.outputs.artifact_name' -and
    $release -cnotmatch 'self-hosted') 'Pass the qualified package to the combined release workflow.'
$package, $publication = $release -csplit '(?m)^  publication:\r?$'
$packageOutputs = [ordered]@{
    'producer-run-id' = 'steps.package.outputs.producer_run_id'
    'producer-run-attempt' = 'steps.package.outputs.producer_run_attempt'
    'artifact-id' = 'steps.upload.outputs.artifact-id'
}
$upstreamRelease = Get-Content -Raw -LiteralPath (Join-Path $ToolkitRoot '.github/workflows/application-release.yml')
$exampleRelease = Get-Content -Raw -LiteralPath (Join-Path $ToolkitRoot 'docs/examples/shared-prequalified-build.yml')
$examplePublication = ($exampleRelease -csplit '(?m)^  publication:\r?$')[1].Replace(('a' * 40), $pin)
Assert-Contract (($publication -replace '\r\n', [char]10).Trim() -ceq ($examplePublication -replace '\r\n', [char]10).Trim()) 'Use the released prequalified handoff and permissions.'
foreach ($name in $packageOutputs.Keys) {
    Assert-Contract ($package.Contains(('      {0}: ${{{{ {1} }}}}' -f $name, $packageOutputs[$name])) -and
        $publication.Contains(('      {0}: ${{{{ fromJSON(needs.package.outputs.{0}) }}}}' -f $name)) -and
        $upstreamRelease -cmatch "(?m)^      ${name}:\r?\n        type: number\r?$") "Missing verified producer handoff for $name."
}
Assert-Contract ($publication -cnotmatch 'github\.run_(?:id|attempt)' -and
    $package.Contains('CLC_LOCK_SHA256: ${{ steps.qualify.outputs.lock_sha256 }}') -and
    $package.Contains('-DependencyLockSha256 $env:CLC_LOCK_SHA256')) 'A release retry must use the original producer and its recorded lock evidence.'
Assert-Contract ($upstreamRelease -cmatch "(?m)^    if: needs\.route\.outputs\.deploy == 'true'\r?$" -and
    $upstreamRelease -cmatch '(?m)^    environment: \$\{\{ needs\.route\.outputs\.environment \}\}\r?$' -and
    $upstreamRelease -cnotmatch '(?m)^\s+deployment:' -and
    ([regex]::Matches($upstreamRelease, 'CLC_ARCHIVE_SHA256: \$\{\{ needs\.release\.outputs\.archive-sha256 \}\}')).Count -eq 2) 'Routing and tracked deployment must use the archive identity verified by publication.'
Assert-Contract ($verify -cnotmatch 'self-hosted') 'PR verification must use only GitHub-hosted runners.'
foreach ($workflow in @($release, $init, $verify, $upstreamRelease)) {
    Assert-Contract ($workflow -cnotmatch 'CLC_RUNTIME_PASSWORD|RuntimeCredential') 'Keep IIS credentials out of GitHub workflows.'
}

$dispatch = $init.Substring(0, $init.IndexOf('permissions:'))
$events = @([regex]::Matches($dispatch, '(?m)^  ([a-z_]+):$') | ForEach-Object { $_.Groups[1].Value })
$inputs = @([regex]::Matches($dispatch, '(?m)^      ([a-z-]+):$') | ForEach-Object { $_.Groups[1].Value })
Assert-Contract (($events -join ',') -ceq 'workflow_dispatch' -and
    ($inputs -join ',') -ceq 'target,operation,adopt-existing,site-name,pool-name,https-bindings' -and
    $dispatch.Contains('options: [DEV, Production]') -and
    $dispatch.Contains('options: [Preview, Initialize, Validate]') -and
    $dispatch -cmatch '(?m)^      adopt-existing:\n        description: .+\n        type: boolean\n        default: false$') 'Unexpected commissioning events, inputs or operations.'
foreach ($name in @('site-name', 'pool-name', 'https-bindings')) {
    Assert-Contract ($dispatch -cmatch "(?m)^      ${name}:\n        description: .+\n        type: string$") "Expected the optional $name override."
}

$admitJob = [regex]::Match($init, '(?ms)^  admit:\n(.*?)(?=^  host:)').Groups[1].Value
Assert-Contract ($admitJob -cmatch '(?m)^    runs-on: ubuntu-latest$' -and
    $admitJob -cnotmatch '(?m)^    (environment|permissions):' -and
    $admitJob -cmatch '(?m)^          APPLICATION_ID: ssrs-web$' -and
    $admitJob -cmatch '(?m)^          CONSUMER_REPOSITORY: clcdpc/ssrs-web$' -and
    $admitJob.Contains('BROAD_RUNTIME_ACCOUNT: ${{ vars.CLC_RUNTIME_ACCOUNT != '''' }}') -and
    $admitJob.Contains('BROAD_HTTPS_BINDINGS: ${{ vars.CLC_HTTPS_BINDINGS != '''' }}') -and
    [regex]::Matches($admitJob, '\bvars\.').Count -eq 2 -and
    $admitJob -cnotmatch 'inputs\.https-bindings') 'Hosted admission must see only the two broader variable presence flags.'
$hostJob = [regex]::Match($init, '(?ms)^  host:\n.*\z')
Assert-Contract ($hostJob.Success -and $hostJob.Value -cmatch '(?m)^    needs: admit$' -and
    $hostJob.Value -cmatch '(?m)^    environment:\n      name: \$\{\{ needs\.admit\.outputs\.target-id \}\}\n      deployment: false$' -and
    $hostJob.Value.Contains('runs-on: [self-hosted, Windows, X64, "${{ needs.admit.outputs.target-id }}"]') -and
    $init -cmatch '(?m)^permissions: \{\}$' -and
    $hostJob.Value -cmatch '(?m)^    permissions:\n      contents: read\n    steps:$') 'Commissioning must use the admitted target runner and ordinary environment without a deployment record.'
$queuePattern = '(?m)^    concurrency:\n(?:^      [^\n]+\n)+'
$initQueue = [regex]::Match($hostJob.Value, $queuePattern)
$deployQueue = [regex]::Match(($upstreamRelease -replace '\r\n', [char]10), $queuePattern)
Assert-Contract ($initQueue.Success -and $deployQueue.Success -and
    $initQueue.Value -ceq $deployQueue.Value.Replace('needs.route.', 'needs.admit.') -and
    $initQueue.Value.Contains('group: clc-application-${{ github.repository }}-${{ needs.admit.outputs.target-id }}') -and
    $initQueue.Value -cmatch '(?m)^      cancel-in-progress: false\n      queue: max$') 'Commissioning and deployment must share the target queue.'

# The pinned example owns checkout isolation and forwards the complete overrides through step environment variables.
$example = (Get-Content -Raw -LiteralPath (Join-Path $ToolkitRoot 'docs/examples/shared-host-commissioning.yml')) -replace '\r\n', [char]10
$checkoutPattern = '(?ms)^  host:\n.*?^    steps:\n(?<checkouts>.*?)^      - name:'
$expectedCheckouts = [regex]::Match($example, $checkoutPattern)
$actualCheckouts = [regex]::Match($init, $checkoutPattern)
Assert-Contract ($expectedCheckouts.Success -and $actualCheckouts.Success -and
    $actualCheckouts.Groups['checkouts'].Value -ceq $expectedCheckouts.Groups['checkouts'].Value.Replace(('a' * 40), $pin)) 'Expected separate credential-free checkouts of the admitted consumer and pinned toolkit commits.'
$wrapperPattern = '(?ms)^          & \./machinery/tools/release/Invoke-ClcHostCommissioning\.ps1 .*\z'
$expectedWrapper = [regex]::Match($example, $wrapperPattern)
$actualWrapper = [regex]::Match($hostJob.Value, $wrapperPattern)
Assert-Contract ($expectedWrapper.Success -and $actualWrapper.Success -and
    $actualWrapper.Value.TrimEnd().Replace('-ConfigurationPath $configurationPath', '-ConfigurationPath (Join-Path $PWD ''consumer/.clc/release.json'')') -ceq $expectedWrapper.Value.TrimEnd() -and
    $init -cnotmatch 'secrets[.\[]|upload-artifact|Invoke-ClcIisDeployment|Restore-ClcIisDeployment|Invoke-Expression') 'Use the pinned commissioning wrapper with all overrides and keep credentials on the host.'
$adoption = [regex]::Match($hostJob.Value, '(?ms)^          if \(\$env:CLC_ADOPT_EXISTING.*?(?=^          & \./machinery)').Value
Assert-Contract ($hostJob.Value.Contains('CLC_ADOPT_EXISTING: ${{ inputs.adopt-existing }}') -and
    $adoption.Contains(" -cnotin @('Preview', 'Initialize')") -and
    $adoption.Contains('ExpectedRuntimeAccount = $env:CLC_RUNTIME_ACCOUNT') -and
    $adoption.Contains('Initialize-ClcDeploymentHost -Operation $env:CLC_OPERATION @hostInputs -AdoptExisting') -and
    $adoption.Contains("'Preview', 'Adopted', 'AlreadyInitialized'") -and
    $adoption -cnotmatch 'HttpsBindings|\.commissioning') 'Adoption must pass only the existing host identity and runtime settings to the public command.'
Import-Module (Join-Path $ToolkitRoot 'src/Clc.Deployment/Clc.Deployment.psd1') -Force
$initialize = Get-Command Initialize-ClcDeploymentHost
$required = @($initialize.ParameterSets[0].Parameters | Where-Object IsMandatory | ForEach-Object Name | Sort-Object)
Assert-Contract (($required -join ',') -ceq 'ApplicationId,Operation,TargetId' -and
    $initialize.Parameters['AdoptExisting'].ParameterType -eq [switch]) 'Unexpected public initialization contract.'

foreach ($case in @(
    @{ tag = 'v1.2.3-dev.4'; id = 'v1-2-3-dev-4'; channel = 'DEV'; target = 'ssrs-web-dev' }
    @{ tag = 'v1.2.3'; id = 'v1-2-3'; channel = 'Production'; target = 'ssrs-web-production' }
    @{ tag = 'v1.2.3-beta.1'; id = 'v1-2-3-beta-1'; channel = 'ArtifactOnly'; target = $null }
    @{ tag = 'v1.2.3-rc.1'; id = 'v1-2-3-rc-1'; channel = 'ArtifactOnly'; target = $null }
)) {
    $identity = Get-ClcApplicationTag $case.tag
    $route = Get-ClcDeploymentRoute $config @{ identity = $identity }
    Assert-Contract ($route.targetId -ceq $case.target -and $identity.releaseId -ceq $case.id -and
        $identity.channel -ceq $case.channel) "Wrong identity for $($case.tag)."
    if ($case.target) {
        Assert-Contract ($route.environment -ceq $case.target -and $route.runtimeEnvironment -ceq 'Production' -and
            ($route.runnerLabels -join '/') -ceq "self-hosted/Windows/X64/$($case.target)") "Wrong route for $($case.tag)."
    } else {
        Assert-Contract ($route.Count -eq 1) "Artifact-only tag $($case.tag) must not select an environment or runner."
    }
}

# Execute the actual hosted job's admission script without scheduling a host.
$block = [regex]::Match($admitJob, '(?m)^        run: \|\n(?<script>(?: {10}[^\n]*\n)+)')
Assert-Contract $block.Success 'The hosted admission script could not be found.'
$bash = if ($IsWindows) {
    Get-Command git -All -CommandType Application | ForEach-Object {
        Join-Path (Split-Path (Split-Path $_.Source)) 'bin/bash.exe'
    } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
} else {
    (Get-Command bash -CommandType Application).Source
}
Assert-Contract (-not [string]::IsNullOrWhiteSpace($bash)) 'Git Bash is required to test Windows workflow admission.'
$work = Join-Path $repository ('artifacts/host-admission/' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$scriptPath = Join-Path $work 'admit.sh'
$outputPath = Join-Path $work 'output'
[IO.File]::WriteAllText($scriptPath, [regex]::Replace($block.Groups['script'].Value, '(?m)^ {10}', ''))
$defaults = @{
    APPLICATION_ID = 'ssrs-web'; CONSUMER_REPOSITORY = 'clcdpc/ssrs-web'
    GITHUB_REPOSITORY = 'clcdpc/ssrs-web'; GITHUB_EVENT_NAME = 'workflow_dispatch'; GITHUB_REF = 'refs/heads/master'
    GITHUB_WORKFLOW_REF = 'clcdpc/ssrs-web/.github/workflows/initialize-deployment.yml@refs/heads/master'
    GITHUB_WORKFLOW_SHA = ('1' * 40); GITHUB_SHA = ('1' * 40); REF_PROTECTED = 'true'
    TARGET = 'DEV'; OPERATION = 'Preview'; GITHUB_OUTPUT = $outputPath
}
$admissionCases = @(
    @{ env = @{}; expected = 'ssrs-web-dev' }
    @{ env = @{ TARGET = 'Production' }; expected = 'ssrs-web-production' }
    @{ env = @{ OPERATION = 'Initialize' }; expected = 'ssrs-web-dev' }
    @{ env = @{ OPERATION = 'Initialize'; TARGET = 'Production' }; expected = 'ssrs-web-production' }
    @{ env = @{ OPERATION = 'Validate' }; expected = 'ssrs-web-dev' }
    @{ env = @{ OPERATION = 'Validate'; TARGET = 'Production' }; expected = 'ssrs-web-production' }
    @{ env = @{ CLC_HTTPS_OVERRIDE = '[]' }; expected = 'ssrs-web-dev' }
    @{ env = @{ GITHUB_REF = 'refs/heads/untrusted' }; expected = '' }
    @{ env = @{ GITHUB_REF = 'refs/tags/master' }; expected = '' }
    @{ env = @{ GITHUB_EVENT_NAME = 'pull_request' }; expected = '' }
    @{ env = @{ GITHUB_REPOSITORY = 'example/ssrs-web' }; expected = '' }
    @{ env = @{ GITHUB_WORKFLOW_REF = 'clcdpc/ssrs-web/.github/workflows/other.yml@refs/heads/master' }; expected = '' }
    @{ env = @{ GITHUB_WORKFLOW_SHA = ('2' * 40) }; expected = '' }
    @{ env = @{ REF_PROTECTED = 'false' }; expected = '' }
    @{ env = @{ TARGET = 'ssrs-web-production' }; expected = '' }
    @{ env = @{ OPERATION = 'Restore' }; expected = '' }
    @{ env = @{}; broader = @{ CLC_RUNTIME_ACCOUNT = 'fixture-account' }; rejected = 'CLC_RUNTIME_ACCOUNT'; expected = '' }
    @{ env = @{}; broader = @{ CLC_HTTPS_BINDINGS = '[{"hostname":"fixture.example.org"}]' }; rejected = 'CLC_HTTPS_BINDINGS'; expected = '' }
    @{ env = @{}; broader = @{ CLC_RUNTIME_ACCOUNT = 'fixture-account'; CLC_HTTPS_BINDINGS = '[]' }
        rejected = 'CLC_RUNTIME_ACCOUNT CLC_HTTPS_BINDINGS'; expected = '' }
    @{ env = @{ OPERATION = 'Initialize' }; broader = @{ CLC_RUNTIME_ACCOUNT = " `t " }; rejected = 'CLC_RUNTIME_ACCOUNT'; expected = '' }
    @{ env = @{ OPERATION = 'Validate' }; broader = @{ CLC_HTTPS_BINDINGS = " `t " }; rejected = 'CLC_HTTPS_BINDINGS'; expected = '' }
    @{ env = @{ CLC_HTTPS_OVERRIDE = '[]' }; broader = @{ CLC_HTTPS_BINDINGS = '[{"hostname":"fixture.example.org"}]' }
        rejected = 'CLC_HTTPS_BINDINGS'; expected = '' }
)
foreach ($case in $admissionCases) {
    [IO.File]::WriteAllText($outputPath, '')
    $start = [Diagnostics.ProcessStartInfo]::new($bash)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $null = $start.Environment.Remove('BASH_ENV')
    foreach ($argument in @('--noprofile', '--norc', '-e', '-o', 'pipefail', $scriptPath.Replace('\', '/'))) {
        $start.ArgumentList.Add($argument)
    }
    foreach ($key in $defaults.Keys) { $start.Environment[$key] = $defaults[$key] }
    foreach ($key in $case.env.Keys) { $start.Environment[$key] = $case.env[$key] }
    $broader = $case['broader'] ?? @{}
    $start.Environment['BROAD_RUNTIME_ACCOUNT'] = ([string]$broader['CLC_RUNTIME_ACCOUNT'] -cne '').ToString().ToLowerInvariant()
    $start.Environment['BROAD_HTTPS_BINDINGS'] = ([string]$broader['CLC_HTTPS_BINDINGS'] -cne '').ToString().ToLowerInvariant()
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(10000)) {
            $process.Kill($true)
            throw 'Commissioning admission fixture timed out.'
        }
        $detail = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        $output = [IO.File]::ReadAllText($outputPath).TrimEnd()
        if ($case.expected) {
            Assert-Contract ($process.ExitCode -eq 0 -and $output -ceq "target-id=$($case.expected)") "Expected host admission: $detail"
        } else {
            Assert-Contract ($process.ExitCode -eq 1 -and -not $output) 'A rejected dispatch must exit without a host route.'
            if ($case['rejected']) {
                Assert-Contract ($detail.TrimEnd() -ceq "::error::Remove repository and organization definitions for $($case.rejected). Configure those variables exclusively in the ordinary target environment.") 'Broader variable rejection must identify the variable names without disclosing values.'
            }
        }
    } finally {
        $process.Dispose()
    }
}
Write-Output "Consumer configuration, routing and $($admissionCases.Count) hosted commissioning admission fixtures passed."

if ($PesterManifest) {
    Import-Module (Resolve-Path -LiteralPath $PesterManifest).Path -Force
    $pester = New-PesterConfiguration
    $pester.Run.Path = @('SharedApplicationRelease', 'SharedReleasePublisher', 'ReleaseApi', 'ReleaseWorkflow',
        'HostedReleaseExecution', 'HostCommissioningWorkflow', 'Contracts', 'HostPreflight', 'IisBindings',
        'Readiness', 'ReadinessTransport', 'Lifecycle', 'Packaging', 'Archive') | ForEach-Object {
        Join-Path $ToolkitRoot "tests/$_.Tests.ps1"
    }
    $pester.Run.PassThru = $true
    $pester.Output.Verbosity = 'Normal'
    $result = Invoke-Pester -Configuration $pester
    Assert-Contract ($result.Result -ceq 'Passed' -and $result.PassedCount -gt 0 -and
        $result.SkippedCount -eq 0 -and $result.NotRunCount -eq 0 -and $result.InconclusiveCount -eq 0) 'Upstream deployment checks did not complete.'
}
