$ErrorActionPreference = 'Stop'
dotnet test "$PSScriptRoot/tests/AiTeam.Tests" -v q
if ($LASTEXITCODE) { exit 1 }
dotnet publish "$PSScriptRoot/src/AiTeam" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o "$PSScriptRoot/dist" -v q
if ($LASTEXITCODE) { exit 1 }
Write-Host "Xong: $PSScriptRoot\dist\AITeam.exe"
