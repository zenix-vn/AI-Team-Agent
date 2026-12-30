# -Release: file .exe kèm sẵn .NET, để đưa lên GitHub Releases.
param([switch]$Release)
$ErrorActionPreference = 'Stop'
dotnet test "$PSScriptRoot/tests/AiTeam.Tests" -v q
if ($LASTEXITCODE) { exit 1 }
dotnet publish "$PSScriptRoot/src/AiTeam" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "$PSScriptRoot/dist" -v q
if ($LASTEXITCODE) { exit 1 }
Write-Host "Xong: $PSScriptRoot\dist\AITeam.exe"
if ($Release) {
    dotnet publish "$PSScriptRoot/src/AiTeam" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$PSScriptRoot/dist/release" -v q
    if ($LASTEXITCODE) { exit 1 }
    Write-Host "Xong: $PSScriptRoot\dist\release\AITeam.exe"
}
