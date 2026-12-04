[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$UnityEditor,
    [switch]$KeepProject,
    [switch]$WithDomainReload
)

$ErrorActionPreference = 'Stop'
$editor = (Get-Item -LiteralPath $UnityEditor).FullName
$repo = Split-Path -Parent $PSScriptRoot
$fixtures = Join-Path $PSScriptRoot 'Tests'
$fixture = Join-Path $fixtures 'AgentDiagnosticsSmoke.cs'
if (-not (Test-Path -LiteralPath (Join-Path $repo 'Packages/com.dotcraft.unity/Runtime/Plugins/Managed/DotCraft.Harness.dll'))) {
    throw 'Prepare the Unity runtime dependencies before running this test.'
}
if (-not (Test-Path -LiteralPath $fixture)) {
    throw 'The Agent Diagnostics test fixture was not found.'
}

function Copy-ProjectFiles([string]$Source, [string]$Destination) {
    $output = & robocopy.exe $Source $Destination /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NJS /NP /XF '*.gen.csproj' '*.gen.csproj.meta' '*.local.asset' '*.local.asset.meta'
    if ($LASTEXITCODE -ge 8) {
        throw "Could not stage '$Source': $($output -join ' ')"
    }
}

$project = (New-Item -Path (Join-Path ([IO.Path]::GetTempPath()) ('DotCraftUnityTests-' + [Guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
$logs = (New-Item -Path (Join-Path $repo 'Logs') -ItemType Directory -Force).FullName
$log = Join-Path $logs ('AgentDiagnosticsSmoke-' + (Split-Path $project -Leaf) + '.log')

try {
    foreach ($folder in 'Packages', 'ProjectSettings', 'Assets/Samples/TowerDefense/Scripts') {
        Copy-ProjectFiles (Join-Path $repo $folder) (Join-Path $project $folder)
    }
    $testFolder = (New-Item -ItemType Directory -Force -Path (Join-Path $project 'Assets/DiagnosticsSmoke/Editor')).FullName
    Get-ChildItem -LiteralPath $fixtures -File -Filter '*.cs' | Copy-Item -Destination $testFolder
    $entryPoint = if ($WithDomainReload) { 'DotCraftUnityTraceDomainReloadSmoke.Run' } else { 'DotCraftUnityDiagnosticsSmoke.Run' }
    $start = [Diagnostics.ProcessStartInfo]::new($editor)
    $start.WorkingDirectory = $project
    foreach ($arg in '-projectPath', $project, '-batchmode', '-nographics',
        '-executeMethod', $entryPoint, '-logFile', $log) {
        $start.ArgumentList.Add($arg)
    }
    foreach ($name in 'DOTCRAFT_API_KEY', 'DEEPSEEK_API_KEY', 'OPENAI_API_KEY', 'ANTHROPIC_API_KEY') {
        [void]$start.Environment.Remove($name)
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit(300000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "Unity diagnostics smoke test timed out. See $log."
        }
        if ($process.ExitCode -ne 0 -or -not (Select-String -LiteralPath $log -Pattern '^DOTCRAFT_DIAGNOSTICS_PASS$' -Quiet)) {
            throw "Unity diagnostics smoke test failed (exit $($process.ExitCode)). See $log."
        }
        Write-Output "Unity diagnostics smoke test passed. See $log."
    } finally {
        $process.Dispose()
    }
} finally {
    if ($KeepProject) {
        Write-Output "Kept isolated Unity project: $project"
    } else {
        Remove-Item -LiteralPath $project -Recurse -Force
    }
}
