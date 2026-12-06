#Requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$revision = '12d78bef2be21999e8a2f771df265844244bfbad'
$inputs = Join-Path $PSScriptRoot 'RuntimeDependencies'
$work = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "dotcraft-upm-$([guid]::NewGuid())")).FullName
$previousPackages = $env:NUGET_PACKAGES
$previousHttpCache = $env:NUGET_HTTP_CACHE_PATH
Push-Location $PSScriptRoot
try {
    $env:NUGET_PACKAGES = Join-Path $work 'packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $work 'http-cache'
    $source = Join-Path $work 'source'
    $feed = (New-Item -ItemType Directory (Join-Path $work 'feed')).FullName
    git init --quiet $source
    git -C $source fetch --no-tags --depth=1 https://github.com/DotHarness/dotcraft.git $revision
    git -C $source -c core.autocrlf=false checkout --quiet --detach FETCH_HEAD
    git -C $source -c core.autocrlf=false apply (Join-Path $inputs 'dotcraft-ai-net10.patch')

    $config = Join-Path $work 'NuGet.Config'
    $feedXml = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources>
    <clear />
    <add key="Runtime" value="$feedXml" />
    <add key="NuGet.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="Runtime"><package pattern="DotCraft.*" /></packageSource>
    <packageSource key="NuGet.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config -Encoding utf8

    $lockName = 'packages.lock.json'
    $lock = Get-Content -LiteralPath (Join-Path $inputs $lockName) -Raw | ConvertFrom-Json -AsHashtable
    $packages = $lock.dependencies['net10.0']
    $version = $packages['DotCraft.Harness'].resolved
    $harness = Join-Path $source 'src/DotCraft.Harness/DotCraft.Harness.csproj'
    $buildProperties = @("-p:Version=$version", "-p:PackageVersion=$version", '-p:ContinuousIntegrationBuild=true')
    dotnet restore $harness --configfile $config @buildProperties
    dotnet build $harness --configuration Release --no-restore @buildProperties
    foreach ($id in $packages.Keys | Where-Object { $_ -like 'DotCraft.*' }) {
        dotnet pack (Join-Path $source "src/$id/$id.csproj") --configuration Release --no-build --output $feed @buildProperties
        $nupkg = Join-Path $feed "$id.$version.nupkg"
        $packages[$id].contentHash = [Convert]::ToBase64String([Security.Cryptography.SHA512]::HashData([IO.File]::ReadAllBytes($nupkg)))
    }

    $projectName = 'RuntimeDependencies.csproj'
    Copy-Item -LiteralPath (Join-Path $inputs $projectName) -Destination $work
    $lock | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath (Join-Path $work $lockName) -Encoding utf8
    & "$PSScriptRoot/New-UnityPackage.ps1" -RuntimeProject (Join-Path $work $projectName) -RestoreConfigFile $config
} finally {
    Pop-Location
    $env:NUGET_PACKAGES = $previousPackages
    $env:NUGET_HTTP_CACHE_PATH = $previousHttpCache
    Remove-Item -LiteralPath $work -Recurse -Force
}
