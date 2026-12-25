#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$DalamudPath = $(if ($env:DALAMUD_HOME) { $env:DALAMUD_HOME } else { Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev' }),
    [string]$OutputDirectory = 'artifacts',
    [ValidatePattern('^\d+\.\d+\.\d+\.\d+$')]
    [string]$Version,
    [ValidateRange(1, 65535)]
    [int]$Revision = 3,
    [string]$DotnetCommand = 'dotnet',
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!(Test-Path -LiteralPath $DalamudPath)) {
    throw "DalamudPath does not exist: $DalamudPath. Pass -DalamudPath pointing to a Chinese Dalamud API 15 installation."
}

$frameworkRoot = (Resolve-Path -LiteralPath $DalamudPath).Path
foreach ($file in @('Dalamud.dll', 'FFXIVClientStructs.dll', 'Lumina.dll', 'Lumina.Excel.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $frameworkRoot $file))) {
        throw "Missing framework assembly: $file in $frameworkRoot"
    }
}

if (![System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $OutputDirectory = Join-Path $repositoryRoot $OutputDirectory
}
$outputRoot = [System.IO.Path]::GetFullPath($OutputDirectory)
if ($outputRoot -eq $repositoryRoot) {
    throw 'OutputDirectory must be separate from the source root.'
}

Push-Location $repositoryRoot
try {
    $project = Join-Path $repositoryRoot 'ZodiacBuddy/ZodiacBuddy.csproj'
    if (!$Version) {
        $Version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
    }
    $buildArgs = @(
        'build', $project,
        '--configuration', 'Release',
        '-m:1',
        '-nr:false',
        "-p:DalamudLibPath=$frameworkRoot\",
        "-p:AssemblyVersion=$Version",
        "-p:FileVersion=$Version",
        "-p:PackageVersion=$Version",
        "-p:InformationalVersion=$Version"
    )
    if ($NoRestore) {
        $buildArgs += '--no-restore'
    }
    & $DotnetCommand @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed with exit code $LASTEXITCODE"
    }

    $builtPackage = Join-Path $repositoryRoot 'ZodiacBuddy/bin/Release/ZodiacBuddyReborn/latest.zip'
    if (!(Test-Path -LiteralPath $builtPackage)) {
        throw "The build did not produce a Dalamud package at $builtPackage."
    }

    [System.IO.Directory]::CreateDirectory($outputRoot) | Out-Null
    $package = Join-Path $outputRoot 'latest.zip'
    Copy-Item -LiteralPath $builtPackage -Destination $package -Force

    $pluginDirectory = Join-Path $outputRoot 'ZodiacBuddyReborn'
    [System.IO.Compression.ZipFile]::ExtractToDirectory($package, $pluginDirectory, $true)

    $manifest = Get-Content -LiteralPath (Join-Path $pluginDirectory 'ZodiacBuddyReborn.json') -Raw | ConvertFrom-Json -AsHashtable
    $assembly = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $pluginDirectory 'ZodiacBuddyReborn.dll'))
    if ($manifest.InternalName -cne 'ZodiacBuddyReborn' -or $assembly.Name -cne $manifest.InternalName -or
        $manifest.AssemblyVersion -ne $Version -or $assembly.Version.ToString() -ne $Version -or
        $manifest.DalamudApiLevel -ne 15) {
        throw 'Unexpected plugin identity, version or Dalamud API level.'
    }

    $tag = "cn-v$Version-r$Revision"
    $download = "$($manifest.RepoUrl)/releases/download/$tag/latest.zip"
    foreach ($field in 'DownloadLinkInstall', 'DownloadLinkUpdate', 'DownloadLinkTesting') {
        $manifest[$field] = $download
    }
    $manifest['DownloadCount'] = 0
    $manifest['LastUpdate'] = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $repoPath = Join-Path $outputRoot 'repo.json'
    ConvertTo-Json -InputObject @($manifest) -Depth 16 | Set-Content -LiteralPath $repoPath -Encoding utf8NoBOM

    Write-Host "Release: $tag"
    Write-Host "Repository manifest: $repoPath"
    Write-Host "Package ready: $package"
    Write-Host "Plugin files: $pluginDirectory"
} finally {
    Pop-Location
}
