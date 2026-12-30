#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ToolkitRoot,
    [Parameter(Mandatory)][string] $ToolsRoot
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
Assert-Contract ($pin -ceq 'a981e65ca4c9791a372d33523b3138974541c8f6') 'Use the released beta.23 toolkit commit.'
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
$companionVersion = '0.1.0-beta.23'
$companionHash = 'UEft+IDMIrpzrQBbyFwknBKHd2xaxCAkJmJS8sAF3ydUkljZ30BKn8hrE/EJJQeJJ/FaisbAIQX5GQhm9jMPJA=='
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

# The shared integration verifier checks caller pins, permissions, argument mappings and publication.
# Keep the SSRS-specific optional inputs and custom producer guarantees here.
Add-Type -Path (Join-Path $ToolsRoot 'yaml/lib/net10.0/YamlDotNet.dll')
$reader = [YamlDotNet.Serialization.DeserializerBuilder]::new().WithDuplicateKeyChecking().Build()
$workflows = Join-Path $repository '.github/workflows'
$init = $reader.Deserialize([IO.File]::ReadAllText((Join-Path $workflows 'initialize-deployment.yml')))
$inputs = $init['on']['workflow_dispatch']['inputs']
Assert-Contract ($init['on'].Count -eq 1 -and $init['jobs'].Count -eq 1 -and
    -not (Compare-Object @('target','operation','adopt-existing','site-name','pool-name','https-bindings') @($inputs.Keys) -CaseSensitive)) 'Keep all six SSRS Web commissioning inputs.'

$release = $reader.Deserialize([IO.File]::ReadAllText((Join-Path $repository $config.producer.workflowPath)))
$package = $release['jobs']['package']
Assert-Contract ($release['on'].Count -eq 1 -and ($release['on']['push']['tags'] -join ',') -ceq 'v*' -and
    $release['jobs'].Count -eq 2 -and $package['runs-on'] -ceq 'windows-2022' -and
    $package['permissions'].Count -eq 1 -and $package['permissions']['contents'] -ceq 'read') 'Use the hosted, read-only tagged producer.'
foreach ($step in $package['steps'] | Where-Object { $_['run'] -match 'Get-ClcVerifiedSource|New-ClcApplicationPackage' }) {
    Assert-Contract ($step['env']['CLC_ALLOW_UNPROTECTED_PRIVATE_REPOSITORY_ID'] -ceq '${{ vars.CLC_ALLOW_UNPROTECTED_PRIVATE_REPOSITORY_ID }}') 'Pass the repository opt-in to each shared source check.'
}
$outputs = $package['outputs']
Assert-Contract ($outputs['producer-run-id'] -ceq '${{ steps.package.outputs.producer_run_id }}' -and
    $outputs['producer-run-attempt'] -ceq '${{ steps.package.outputs.producer_run_attempt }}' -and
    $outputs['artifact-id'] -ceq '${{ steps.upload.outputs.artifact-id }}') 'Publication must receive the original producer and artifact.'
$steps = $package['steps']
$build = $steps | Where-Object { $_['id'] -ceq 'package' }
$upload = $steps | Where-Object { $_['id'] -ceq 'upload' }
Assert-Contract ($build['env']['CLC_LOCK_SHA256'] -ceq '${{ steps.qualify.outputs.lock_sha256 }}' -and
    $build['run'].Contains('New-ClcApplicationPackage.ps1') -and $build['run'].Contains('-QualifiedPublishRoot') -and
    $build['run'].Contains('-DependencyLockSha256 $env:CLC_LOCK_SHA256') -and
    $upload['with']['name'] -ceq '${{ steps.package.outputs.artifact_name }}' -and
    $upload['with']['path'] -ceq '${{ steps.package.outputs.artifact_path }}/release.zip') 'Upload only the qualified release with its original lock digest.'

foreach ($file in Get-ChildItem -LiteralPath $workflows -Filter '*.yml') {
    $workflow = [IO.File]::ReadAllText($file.FullName)
    Assert-Contract ($workflow -cnotmatch 'self-hosted|workflow_run|CLC_RUNTIME_PASSWORD|RuntimeCredential|TOOLKIT_READ_TOKEN') 'Host operations belong to the pinned workflows and IIS credentials stay on the host.'
}
$verify = $reader.Deserialize([IO.File]::ReadAllText((Join-Path $workflows 'verify.yml')))
foreach ($job in @($package, $verify['jobs']['windows-deployment-compatibility'])) {
    $checkout = @($job['steps'] | Where-Object { $_['with']?['repository'] -ceq 'clcdpc/clc-deployment' })
    Assert-Contract ($checkout.Count -eq 1 -and $checkout[0]['with']['ref'] -ceq $pin) 'The Windows qualification checkout must match the toolkit pin.'
    $sdk = @($job['steps'] | Where-Object { $_['uses'] -clike 'actions/setup-dotnet@*' })
    Assert-Contract ($sdk.Count -eq 1 -and $sdk[0]['with']['dotnet-version'] -ceq '${{ steps.sdk.outputs.version }}' -and
        -not $sdk[0]['with'].ContainsKey('global-json-file')) 'Install the exact application SDK in both jobs without rolling forward to a newer feature band.'
}

foreach ($case in @(
    @{ tag = 'v1.2.3-dev.4'; id = 'v1-2-3-dev-4'; channel = 'DEV'; target = 'ssrs-web-dev'; group = 'clc-deployment-dev' }
    @{ tag = 'v1.2.3'; id = 'v1-2-3'; channel = 'Production'; target = 'ssrs-web-production'; group = 'clc-deployment-production' }
    @{ tag = 'v1.2.3-beta.1'; id = 'v1-2-3-beta-1'; channel = 'ArtifactOnly'; target = $null }
    @{ tag = 'v1.2.3-rc.1'; id = 'v1-2-3-rc-1'; channel = 'ArtifactOnly'; target = $null }
)) {
    $identity = Get-ClcApplicationTag $case.tag
    $route = Get-ClcDeploymentRoute $config @{ identity = $identity }
    Assert-Contract ($route.targetId -ceq $case.target -and $identity.releaseId -ceq $case.id -and
        $identity.channel -ceq $case.channel) "Wrong identity for $($case.tag)."
    if ($case.target) {
        Assert-Contract ($route.environment -ceq $case.target -and $route.runtimeEnvironment -ceq 'Production' -and
            $route.runnerGroup -ceq $case.group -and -not $route.Contains('runnerLabels')) "Wrong route for $($case.tag)."
    } else {
        Assert-Contract ($route.Count -eq 1) "Artifact-only tag $($case.tag) must not select an environment or runner."
    }
}

# The pinned ReleaseWorkflow fixtures exercise protected dispatch, overrides and host routing.
Import-Module (Join-Path $ToolsRoot 'pester/Pester.psd1') -Force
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
