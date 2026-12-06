[CmdletBinding(DefaultParameterSetName = 'Archive')]
param(
    [Parameter(Mandatory, ParameterSetName = 'PrepareProject')]
    [string]$UnityEditor,
    [Parameter(Mandatory, ParameterSetName = 'PrepareProject')]
    [switch]$PrepareProject,
    [string]$RuntimeProject = (Join-Path $PSScriptRoot 'RuntimeDependencies/RuntimeDependencies.csproj'),
    [string]$RestoreConfigFile
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ($PrepareProject) {
    $editorRoot = (Get-Item -LiteralPath $UnityEditor).DirectoryName
    $editorFramework = Join-Path $editorRoot 'CoreCLR/lib'
    $playerFramework = Join-Path $editorRoot 'Data/PlaybackEngines/windowsstandalonesupport/Variations/CoreCLRShared/x64/CoreCLR/lib'
    if (!(Test-Path (Join-Path $editorFramework 'System.Private.CoreLib.dll')) -or
        !(Test-Path (Join-Path $playerFramework 'System.Private.CoreLib.dll'))) {
        throw 'Select a Unity 7 CoreCLR Editor with Windows x64 Player build support installed.'
    }
    $framework = @(Get-ChildItem $editorFramework -File -Filter '*.dll' | ForEach-Object Name)
    $playerFrameworkNames = @(Get-ChildItem $playerFramework -File -Filter '*.dll' | ForEach-Object Name)
    if (Compare-Object $framework $playerFrameworkNames) {
        throw 'Unity Editor and Windows x64 Player disagree on framework DLLs. Review the support matrix.'
    }
} else {
    $version = (Get-Content (Join-Path $repo 'ProjectSettings/ProjectVersion.txt') -TotalCount 1).Split(' ')[1]
    $framework = Get-Content -LiteralPath (Join-Path $PSScriptRoot "RuntimeDependencies/unity-$version-framework.txt")
}

$project = (Get-Item -LiteralPath $RuntimeProject).FullName
$restore = @('restore', $project, '--locked-mode')
if ($RestoreConfigFile) {
    $restore += @('--configfile', (Get-Item -LiteralPath $RestoreConfigFile).FullName)
}
& dotnet @restore
if ($LASTEXITCODE -ne 0) { throw 'Locked dependency restore failed.' }
$assets = Get-Content -Raw (Join-Path (Split-Path -Parent $project) 'obj/project.assets.json') | ConvertFrom-Json -AsHashtable
$graph = $assets.targets['net10.0/win-x64']
if (!$graph) { throw 'The Windows x64 runtime graph is missing.' }

$shellPackages = @($graph.Keys | Where-Object {
    $_ -match '^(System\.Management\.Automation|Microsoft\.PowerShell(?:\.[^/]+)?|Microsoft\.Management\.Infrastructure(?:\.[^/]+)?|DotCraft\.Shell(?:\.[^/]+)?)/'
})
if ($shellPackages.Count -ne 0) {
    throw "The Unity runtime must not include Shell or PowerShell dependencies: $($shellPackages -join ', ')"
}

$source = Join-Path $repo 'Packages/com.dotcraft.unity'
$manifest = Get-Content -Raw (Join-Path $source 'package.json') | ConvertFrom-Json
$artifacts = (New-Item -Path (Join-Path $PSScriptRoot 'artifacts') -ItemType Directory -Force).FullName
$work = Join-Path $artifacts ("staging-" + [Guid]::NewGuid().ToString('N'))
$archive = Join-Path $artifacts "$($manifest.name)-$($manifest.version).tgz"

function New-AssetGuid([string]$Name) {
    $hex = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes("$($manifest.name)/$Name".ToLowerInvariant())))
    $hex.Substring(0, 32).ToLowerInvariant()
}

function Set-PluginMeta([string]$Dll, [string]$Kind, [bool]$CheckReferences) {
    $name = Split-Path -Leaf $Dll
    $guid = New-AssetGuid "runtime/plugins/$Kind/$name"
    $cpu = if ($Kind -eq 'Managed') { 'AnyCPU' } else { 'x86_64' }
    $explicit = if ($Kind -eq 'Managed') { 1 } else { 0 }
    $validate = if ($CheckReferences) { 1 } else { 0 }
    @"
fileFormatVersion: 2
guid: $guid
PluginImporter:
  externalObjects: {}
  serializedVersion: 2
  iconMap: {}
  executionOrder: {}
  defineConstraints: []
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: $explicit
  validateReferences: $validate
  platformData:
  - first:
      '': Any
    second:
      enabled: 0
      settings: {}
  - first:
      Editor: Editor
    second:
      enabled: 1
      settings:
        CPU: $cpu
        DefaultValueInitialized: true
        OS: Windows
  - first:
      Standalone: Win64
    second:
      enabled: 1
      settings:
        CPU: $cpu
  userData:
  assetBundleName:
  assetBundleVariant:
"@ | Set-Content -LiteralPath "$Dll.meta" -Encoding utf8
}

function Add-PackageEntries([string]$Package, [string]$Target) {
    $gzip = [System.IO.Compression.GZipStream]::new([IO.File]::Create($Target), [System.IO.Compression.CompressionLevel]::Optimal)
    $writer = [System.Formats.Tar.TarWriter]::new($gzip, [System.Formats.Tar.TarEntryFormat]::Ustar)
    try {
        foreach ($item in Get-ChildItem -LiteralPath $Package -Recurse -File | Sort-Object FullName) {
            $path = [IO.Path]::GetRelativePath($Package, $item.FullName).Replace('\', '/')
            $entry = [System.Formats.Tar.UstarTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, "package/$path")
            $entry.ModificationTime = [DateTimeOffset]::UnixEpoch
            $entry.Mode = [System.IO.UnixFileMode]'UserRead,UserWrite,GroupRead,OtherRead'
            $entry.DataStream = [IO.File]::OpenRead($item.FullName)
            try { $writer.WriteEntry($entry) } finally { $entry.DataStream.Dispose() }
        }
    } finally {
        $writer.Dispose()
        $gzip.Dispose()
    }
}

try {
    $content = (New-Item -ItemType Directory -Path (Join-Path $work 'package') -Force).FullName
    foreach ($file in 'package.json', 'package.json.meta', 'Editor.meta', 'Runtime.meta') {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $content
    }
    foreach ($folder in 'Editor', 'Runtime') {
        $destination = (New-Item -Path (Join-Path $content $folder) -ItemType Directory).FullName
        Get-ChildItem -LiteralPath (Join-Path $source $folder) |
            Where-Object Name -notin 'Plugins', 'Plugins.meta' |
            Where-Object Name -notlike '*.gen.csproj*' |
            Copy-Item -Destination $destination -Recurse
    }
    if (!$PrepareProject) {
        Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $content
    }
    $pluginRoot = Join-Path $content 'Runtime/Plugins'
    $contributed = [System.Collections.Generic.List[string]]::new()
    $notices = [System.Collections.Generic.Dictionary[string, System.Collections.Generic.List[string]]]::new([StringComparer]::Ordinal)
    $staged = @{}

    foreach ($identity in ($graph.Keys | Sort-Object)) {
        $id = ($identity -split '/', 2)[0]
        $lib = $assets.libraries[$identity]
        $package = $assets.packageFolders.Keys |
            ForEach-Object { Join-Path $_ $lib.path } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } |
            Select-Object -First 1
        if (!$package) { throw "Restored package not found in cache: $identity" }
        $present = $false
        $copyright = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

        foreach ($section in 'runtime', 'native') {
            foreach ($asset in $graph[$identity][$section].Keys) {
                if (!$asset.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase)) { continue }
                $name = Split-Path -Leaf $asset
                if ($name -in $framework) { continue }
                if ($name -match '^Unity(Editor|Engine)(\.|$)') { throw "Unexpected Unity assembly from $identity" }
                if ($staged.ContainsKey($name)) { throw "Conflicting runtime asset $name from $identity and $($staged[$name])" }
                $from = Join-Path $package $asset
                $kind = 'Managed'
                try { [void][Reflection.AssemblyName]::GetAssemblyName($from) }
                catch [System.BadImageFormatException] { $kind = 'Native' }
                if ($section -eq 'native' -and $kind -ne 'Native') { throw "Expected native asset: $identity/$asset" }
                $bucket = Join-Path $pluginRoot $kind
                New-Item -Path $bucket -ItemType Directory -Force | Out-Null
                $to = Join-Path $bucket $name
                Copy-Item -LiteralPath $from -Destination $to
                Set-PluginMeta $to $kind ($kind -eq 'Managed')
                $staged[$name] = $identity
                $present = $true
                if (!$PrepareProject -and $kind -eq 'Managed') {
                    $notice = [Diagnostics.FileVersionInfo]::GetVersionInfo($from).LegalCopyright
                    if ($notice) { [void]$copyright.Add($notice) }
                }
            }
        }
        if (!$present -or $PrepareProject) { continue }

        $nuspec = Get-ChildItem -LiteralPath $package -File -Filter '*.nuspec' | Select-Object -First 1
        [xml]$xml = Get-Content -LiteralPath $nuspec.FullName -Raw
        $metadata = $xml.package.metadata
        $license = $metadata.license
        $licenseText = if ($license -is [string]) { $license } else { $license.InnerText }
        if (!$licenseText) { throw "No license recorded for $identity; review before packaging." }
        if ($metadata.copyright) { [void]$copyright.Add($metadata.copyright) }
        $declaredLicense = if ($license.type -eq 'file') { 'see notice below' } else { $licenseText }
        $attribution = if ($copyright.Count -ne 0) { $copyright -join ' / ' } else { $metadata.authors }
        $contributed.Add("- $id ($declaredLicense) -- $attribution")

        $licenseFiles = @($lib.files | Where-Object { $_ -match '(?i)^(license|copying|notice|third[ -]?party)' })
        if ($license.type -eq 'file' -and $licenseText -notin $licenseFiles) { $licenseFiles += $licenseText }
        foreach ($file in $licenseFiles) {
            $body = (Get-Content -Raw -LiteralPath (Join-Path $package $file)).Replace([string][char]13, '').Trim()
            if (!$notices.ContainsKey($body)) { $notices[$body] = [System.Collections.Generic.List[string]]::new() }
            $notices[$body].Add("$id / $file")
        }
    }

    foreach ($name in 'DotCraft.Harness.dll', 'DotCraft.Core.dll', 'Microsoft.Extensions.Hosting.dll', 'e_sqlite3.dll') {
        if (!$staged.ContainsKey($name)) { throw "Required runtime asset was not staged: $name" }
    }
    $asmdef = Get-Content -Raw (Join-Path $content 'Runtime/DotCraft.UnitySdk.asmdef') | ConvertFrom-Json
    foreach ($name in $asmdef.precompiledReferences) {
        if (!$staged.ContainsKey($name)) { throw "Missing precompiled reference: $name" }
    }

    if (!$PrepareProject) {
        & {
            '# Third-party notices'
            ''
            $contributed
            foreach ($notice in $notices.GetEnumerator()) {
                ''
                '### ' + ($notice.Value -join ', ')
                ''
                '~~~~text'
                $notice.Key
                '~~~~'
            }
        } | Set-Content -LiteralPath (Join-Path $content 'Third Party Notices.md') -Encoding utf8
    }

    foreach ($asset in @(Get-ChildItem -LiteralPath $content -Recurse)) {
        if ($asset.Extension -eq '.meta' -or (Test-Path -LiteralPath "$($asset.FullName).meta")) { continue }
        $relativePath = [IO.Path]::GetRelativePath($content, $asset.FullName).Replace('\', '/')
        $guid = New-AssetGuid $relativePath
        $lines = @('fileFormatVersion: 2', "guid: $guid")
        if ($asset.PSIsContainer) { $lines += 'folderAsset: yes' }
        $lines | Set-Content -LiteralPath "$($asset.FullName).meta" -Encoding utf8
    }

    if ($PrepareProject) {
        $sdkPackages = Join-Path $editorRoot 'Data/MSBuild/sdk-nugets'
        if (!(Test-Path -LiteralPath $sdkPackages -PathType Container)) {
            throw 'The selected Editor does not include Unity MSBuild SDKs.'
        }
        $targetRuntime = Join-Path $source 'Runtime'
        $targetPlugins = Join-Path $targetRuntime 'Plugins'
        if (Test-Path -LiteralPath $targetPlugins) { Remove-Item -LiteralPath $targetPlugins -Recurse -Force }
        Move-Item -LiteralPath $pluginRoot, "$pluginRoot.meta" -Destination $targetRuntime -Force
        $sdkSource = [Security.SecurityElement]::Escape($sdkPackages)
        @"
<configuration>
  <packageSources>
    <add key="Unity Source" value="$sdkSource" />
  </packageSources>
</configuration>
"@ | Set-Content -LiteralPath (Join-Path $repo 'NuGet.config') -Encoding utf8
        Write-Output "Prepared $($staged.Count) runtime DLLs for the Unity project."
        return
    }

    $temporaryArchive = Join-Path $work 'package.tgz'
    Add-PackageEntries $content $temporaryArchive
    Move-Item -LiteralPath $temporaryArchive -Destination $archive -Force
    Write-Output "Packaged $($staged.Count) runtime DLLs: $archive"
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
