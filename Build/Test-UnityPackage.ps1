#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$UnityEditor,
    [Parameter(Mandatory)]
    [string]$Package
)

$ErrorActionPreference = 'Stop'

function Invoke-GateProcess {
    param(
        [string]$Executable,
        [string]$WorkingDirectory,
        [string[]]$Arguments,
        [int]$TimeoutSeconds,
        [string]$Log,
        [string]$Marker,
        [string]$Stage
    )

    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.WorkingDirectory = $WorkingDirectory
    $start.UseShellExecute = $false
    foreach ($argument in $Arguments) {
        $start.ArgumentList.Add($argument)
    }
    foreach ($name in 'DOTCRAFT_API_KEY', 'DEEPSEEK_API_KEY', 'OPENAI_API_KEY', 'ANTHROPIC_API_KEY') {
        [void]$start.Environment.Remove($name)
    }
    $start.Environment['NO_PROXY'] = @('127.0.0.1', 'localhost', $start.Environment['NO_PROXY']) -join ','

    $process = [Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            if (-not $process.HasExited) {
                $process.Kill($true)
                [void]$process.WaitForExit(15000)
            }
            throw "$Stage timed out after $TimeoutSeconds seconds."
        }
        if ($process.ExitCode -ne 0 -or
            -not (Test-Path -LiteralPath $Log -PathType Leaf) -or
            -not (Select-String -LiteralPath $Log -Pattern $Marker -Quiet)) {
            throw "$Stage failed (exit $($process.ExitCode), expected success marker $Marker)."
        }
    } finally {
        $process.Dispose()
    }
}

$work = $null
$log = $null
try {
    if (-not $IsWindows) {
        throw 'The Unity package gate requires Windows and a Unity 7 Editor with Windows x64 Player support.'
    }
    if (-not [IO.Path]::IsPathFullyQualified($UnityEditor) -or
        -not (Test-Path -LiteralPath $UnityEditor -PathType Leaf)) {
        throw '-UnityEditor must be the absolute path to Unity.exe.'
    }
    if (-not [IO.Path]::IsPathFullyQualified($Package) -or
        -not (Test-Path -LiteralPath $Package -PathType Leaf) -or
        [IO.Path]::GetExtension($Package) -ne '.tgz') {
        throw '-Package must be the absolute path to the built .tgz.'
    }

    $editor = Get-Item -LiteralPath $UnityEditor
    if ($editor.Name -ne 'Unity.exe' -or
        $editor.VersionInfo.ProductVersion -notmatch '^(7000\.\d+\.\d+[abfp]\d+)(?:_|$)') {
        throw '-UnityEditor must point to a Unity 7 Unity.exe.'
    }
    $editorVersion = $Matches[1]
    $playerFramework = Join-Path $editor.DirectoryName 'Data/PlaybackEngines/windowsstandalonesupport/Variations/CoreCLRShared/x64/CoreCLR/lib/System.Private.CoreLib.dll'
    if (-not (Test-Path -LiteralPath $playerFramework -PathType Leaf)) {
        throw 'Windows x64 CoreCLR Player support was not found in the selected Unity Editor.'
    }

    $work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) (
        'DotCraftUnityPackage-' + [Guid]::NewGuid().ToString('N')))).FullName
    $project = Join-Path $work 'Project'
    $fixtures = Join-Path $PSScriptRoot 'Tests/UnityPackage'
    $player = Join-Path $work 'Player/UnityPackage.exe'

    foreach ($folder in 'Assets/Editor', 'Packages', 'ProjectSettings') {
        [void](New-Item -ItemType Directory -Path (Join-Path $project $folder))
    }
    Copy-Item -LiteralPath $Package -Destination (Join-Path $project 'Packages/sdk.tgz')
    @{
        dependencies = @{
            'com.dotcraft.unity' = 'file:sdk.tgz'
            'com.unity.modules.uielements' = '1.0.0'
        }
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') -Encoding utf8
    "m_EditorVersion: $editorVersion" | Set-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') -Encoding utf8
    Copy-Item -LiteralPath (Join-Path $fixtures 'UnityPackageEditor.cs') -Destination (Join-Path $project 'Assets/Editor')
    foreach ($source in 'UnityPackagePlayer.cs', 'UnityPackageProvider.cs') {
        Copy-Item -LiteralPath (Join-Path $fixtures $source) -Destination (Join-Path $project 'Assets')
    }

    $log = Join-Path $work 'editor.log'
    Invoke-GateProcess -Executable $editor.FullName -WorkingDirectory $project -TimeoutSeconds 600 `
        -Log $log -Stage 'Unity package import and Player build' -Marker '^DOTCRAFT_UNITY_PACKAGE_BUILD_PASS$' `
        -Arguments @('-batchmode', '-nographics', '-quit', '-projectPath', $project, '-buildTarget', 'Win64',
            '-executeMethod', 'UnityPackageEditor.Build', '-logFile', $log)
    if (-not (Test-Path -LiteralPath $player -PathType Leaf)) {
        throw 'The Unity build did not produce the expected Player executable.'
    }

    $log = Join-Path $work 'player.log'
    Invoke-GateProcess -Executable $player -WorkingDirectory (Split-Path -Parent $player) -TimeoutSeconds 90 `
        -Log $log -Stage 'Unity package Player turn' -Marker '^DOTCRAFT_UNITY_PACKAGE_PLAYER_PASS$' `
        -Arguments @('-batchmode', '-nographics', '-logFile', $log)

    Remove-Item -LiteralPath $work -Recurse -Force
    Write-Output "Unity $editorVersion Windows x64 CoreCLR package gate passed: $Package"
    exit 0
} catch {
    $failure = $_.Exception.Message
    if ($log -and (Test-Path -LiteralPath $log -PathType Leaf)) {
        Get-Content -LiteralPath $log -Tail 50 -ErrorAction SilentlyContinue | Write-Host
    }
    if ($work) {
        Write-Host "Retained Unity package gate files and logs: $work"
    }
    Write-Error -ErrorAction Continue -Message "Unity package gate failed: $failure"
    exit 1
}
