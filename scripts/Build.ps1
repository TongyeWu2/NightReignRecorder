param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Push-Location -LiteralPath $projectRoot
try {
    if(-not $SkipTests) {
        dotnet run --project NightReignRecorder.Tests/NightReignRecorder.Tests.csproj -c Release -- test-output
        if($LASTEXITCODE -ne 0) { throw 'Tests failed; publishing stopped.' }
    }
    dotnet publish NightReignRecorder/NightReignRecorder.csproj -c Release --no-self-contained -o dist/NightReignRecorder --nologo
    if($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    dotnet publish NightReignLauncher/NightReignLauncher.csproj -c Release --no-self-contained -o dist/NightReignLauncher --nologo
    if($LASTEXITCODE -ne 0) { throw 'Launcher publish failed.' }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $projectRoot 'dist\NightReignRecorder\使用说明.md') -Force
    New-Item -ItemType Directory -Path (Join-Path $projectRoot 'dist\NightReignRecorder\notices') -Force | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $projectRoot 'notices') -Filter '*-LICENSE.txt' -File | Copy-Item -Destination (Join-Path $projectRoot 'dist\NightReignRecorder\notices') -Force
    Write-Output 'Ready: dist\NightReignRecorder\NightReignRecorder.exe'
}
finally { Pop-Location }
