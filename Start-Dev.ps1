[CmdletBinding()]
param([switch]$Restore, [switch]$BuildOnly, [string]$OutputDirectory = '')

$ErrorActionPreference = 'Stop'
if ($Restore) { & (Join-Path $PSScriptRoot 'Restore-NativeSdk.ps1') }
else { & (Join-Path $PSScriptRoot 'Restore-NativeSdk.ps1') -VerifyOnly }
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw 'Visual Studio Installer was not found. Install the WinUI development workload first.'
}
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'Visual Studio x64 MSBuild was not found.' }

# Keep copied WinUI/native notices below Windows path limits. A caller can use
# a shorter absolute directory when the checkout itself has a long path.
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot 'artifacts\dev' }
$binaryDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$project = Join-Path $PSScriptRoot 'Fonado.Windows\Fonado.Windows.csproj'
$arguments = @(
    $project,
    '/p:Configuration=Debug', '/p:Platform=x64', '/p:RuntimeIdentifier=win-x64',
    '/p:WindowsPackageType=None', '/p:WindowsAppSDKSelfContained=true',
    '/p:FonadoDesignPreview=false',
    "/p:OutputPath=$binaryDirectory\", '/p:AppendTargetFrameworkToOutputPath=false', '/p:AppendRuntimeIdentifierToOutputPath=false',
    '/p:AppxPackageSigningEnabled=false', '/v:minimal', '/nologo'
)
if ($Restore) { $arguments += '/restore' }
& $msbuild @arguments
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
if (-not $BuildOnly) {
    $executable = Join-Path $binaryDirectory 'Fonado.Windows.exe'
    Start-Process -FilePath $executable -WorkingDirectory $binaryDirectory
}
