#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$NativeSdkArchivePath,
    [Parameter(Mandatory)][string]$NativeNoticesDirectory,
    [string]$VCLibsPath = '',
    [string]$OutputDirectory = ''
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Use x64 PowerShell 7 on Windows.'
}
$archive = (Resolve-Path -LiteralPath $NativeSdkArchivePath).ProviderPath
if ($VCLibsPath) { $VCLibsPath = (Resolve-Path -LiteralPath $VCLibsPath).ProviderPath }
$notices = (Resolve-Path -LiteralPath $NativeNoticesDirectory).ProviderPath
if (-not (Test-Path -LiteralPath $archive -PathType Leaf) -or -not (Test-Path -LiteralPath $notices -PathType Container)) {
    throw 'Supply the pinned runtime ZIP and the extracted source-specific Notices directory.'
}
$version = '0.2.4.0'
$manifest = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Fonado.Windows\Package.appxmanifest') -Raw)
$desktop = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Fonado.Windows\app.manifest') -Raw)
$project = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Fonado.Windows\Fonado.Windows.csproj') -Raw)
if ($manifest.Package.Identity.Version -ne $version -or $desktop.assembly.assemblyIdentity.version -ne $version -or
    $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText -ne '0.2.4') {
    throw 'Expected application version 0.2.4 and package version 0.2.4.0.'
}
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'Builds\windows\Store-0.2.4'
}
$output = [System.IO.Path]::GetFullPath($OutputDirectory, (Get-Location).Path)
if ((Test-Path -LiteralPath $output) -and (Get-ChildItem -LiteralPath $output -Force | Select-Object -First 1)) {
    throw 'Choose a new or empty output directory to avoid mixing packages.'
}
& (Join-Path $PSScriptRoot 'Verify-Source.ps1')
# Never reuse a previous compiler cache or bring local credentials into the build.
# Long sandbox TEMP paths break MSBuild's generated editorconfig and XAML outputs.
# Use a private, fresh sibling of the source tree when TEMP is too deep.
$stageRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
if ($stageRoot.Length -gt 70) { $stageRoot = Split-Path -Parent $PSScriptRoot }
$stageName = 'fw024-' + [guid]::NewGuid().ToString('N').Substring(0,12)
$stage = Join-Path $stageRoot $stageName
New-Item -ItemType Directory -Path $stage -ErrorAction Stop | Out-Null
try {
    Get-ChildItem -LiteralPath $PSScriptRoot -File | Where-Object {
        $_.Extension -in @('.ps1','.md','.txt','.slnx','.json','.Config') -or $_.Name -eq 'LICENSE'
    } | Copy-Item -Destination $stage
    foreach ($name in @('Fonado.Windows','ThirdParty','tests')) {
        $base = Join-Path $PSScriptRoot $name
        foreach ($file in (Get-ChildItem -LiteralPath $base -Recurse -File)) {
            $relative = [System.IO.Path]::GetRelativePath($PSScriptRoot,$file.FullName)
            if ($relative -match '(^|[\\/])(bin|obj|AppPackages|artifacts|\.sdk|\.vs)([\\/]|$)' -or $file.Extension -eq '.user') { continue }
            $target = Join-Path $stage $relative
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
    }
    Push-Location -LiteralPath $stage
    try {
        & ./Test.ps1 -Configuration Release
        if ($VCLibsPath) { & ./Restore-StoreDependencies.ps1 -VCLibsPath $VCLibsPath }
        & ./Build-StoreBeta.ps1 -Restore -NativeSdkArchivePath $archive -NativeNoticesDirectory $notices -OutputDirectory $output
        $candidate = Join-Path $output "packages\Fonado.Windows_${version}_x64.msixupload"
        $hash = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash
        $check = Get-Content -LiteralPath (Join-Path $output 'package-check.json') -Raw | ConvertFrom-Json
        if ($check.status -ne 'local_package_checks_passed' -or $check.version -ne $version -or
            $check.architecture -ne 'x64' -or $check.uploadSha256 -ne $hash) {
            throw 'The verified package report does not match the final x64 upload file.'
        }
        "$hash  $([System.IO.Path]::GetFileName($candidate))" | Set-Content -LiteralPath "$candidate.sha256" -Encoding ascii
        Write-Output "Validated unsigned candidate $candidate"
        Write-Output "SHA-256 $hash"
    } finally { Pop-Location }
} finally {
    # Only the randomly generated build directory belongs to this invocation.
    $resolved = Get-Item -LiteralPath $stage -Force
    if ($resolved.Name -ne $stageName -or $resolved.Parent.FullName -ne [System.IO.Path]::TrimEndingDirectorySeparator($stageRoot) -or
        ($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected staging path. Automatic cleanup skipped.'
    }
    Remove-Item -LiteralPath $resolved.FullName -Recurse -Force
}
