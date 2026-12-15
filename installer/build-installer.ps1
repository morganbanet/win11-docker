# Builds the Win11 Docker installer: publishes the self-contained exe, then compiles Win11Docker.iss
# with Inno Setup 6. The installer lands in installer\Output.
#   powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
param(
    [string]$Iscc
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\Win11Docker\Win11Docker.csproj'

if (-not $Iscc) {
    $Iscc = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup), or pass -Iscc <path to ISCC.exe>.' }
}

$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project" }

$publish = Join-Path $PSScriptRoot 'obj\publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    --nologo -v q -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

& $Iscc /Q "/DAppVersion=$version" "/DSourceExe=$publish\Win11Docker.exe" (Join-Path $PSScriptRoot 'Win11Docker.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
Get-Item (Join-Path $PSScriptRoot "Output\Win11Docker-v$version-win-x64-setup.exe")
