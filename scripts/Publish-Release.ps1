param([string]$Version='2.9.0', [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
if($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a semantic version such as 2.8.0.' }
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$stage = Join-Path $projectRoot ('dist\release-stage-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
Push-Location -LiteralPath $projectRoot
try {
    if(-not $SkipTests) {
        dotnet run --project NightReignRecorder.Tests -c Release -- test-output/release
        if($LASTEXITCODE -ne 0) { throw 'Regression tests failed.' }
    }
    foreach($project in @('NightReignRecorder','NightReignLauncher')) {
        $output = Join-Path $stage $project
        dotnet publish ($project+'/'+$project+'.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false ('-p:Version='+$Version) -o $output --nologo
        if($LASTEXITCODE -ne 0) { throw ('Publish failed: '+$project) }
        if(-not (Test-Path -LiteralPath (Join-Path $output 'coreclr.dll'))) { throw 'Self-contained runtime missing.' }
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $projectRoot 'scripts\Install-Shortcuts.ps1') -Destination $stage
    [IO.File]::WriteAllLines((Join-Path $stage 'Create-Desktop-Shortcuts.cmd'), @('@echo off','powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-Shortcuts.ps1"','if errorlevel 1 pause'), [Text.Encoding]::ASCII)
    $notices = Join-Path $stage 'NightReignRecorder\notices'
    [IO.Directory]::CreateDirectory($notices) | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $projectRoot 'notices') -Filter '*-LICENSE.txt' -File | Copy-Item -Destination $notices
    [IO.Directory]::CreateDirectory((Join-Path $stage 'docs\images')) | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $projectRoot 'docs\images') -Filter '*.png' -File | Copy-Item -Destination (Join-Path $stage 'docs\images')
    Get-ChildItem -LiteralPath (Join-Path $projectRoot 'docs') -Filter '*.md' -File | Copy-Item -Destination (Join-Path $stage 'docs')
    $private = @(Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object {
        $_.Name -match '^(config|blacklist|encounters|profile-cache|session-state|tencent-sync-status)\.json|credentials|\.pdb$|\.(bak|tmp)$'
    })
    if($private.Count -gt 0) { throw 'Unexpected personal data or debug symbols in release stage.' }
    $zip = Join-Path $projectRoot ('dist\NightReignRecorder-V'+$Version+'-Windows-x64.zip')
    Compress-Archive -LiteralPath @((Join-Path $stage 'NightReignRecorder'),(Join-Path $stage 'NightReignLauncher'),(Join-Path $stage 'README.md'),(Join-Path $stage 'LICENSE'),(Join-Path $stage 'Install-Shortcuts.ps1'),(Join-Path $stage 'Create-Desktop-Shortcuts.cmd'),(Join-Path $stage 'docs')) -DestinationPath $zip -CompressionLevel Optimal -Force
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksum = $zip+'.sha256'
    [IO.File]::WriteAllText($checksum, $hash+'  '+[IO.Path]::GetFileName($zip)+[Environment]::NewLine, [Text.Encoding]::ASCII)
    [ordered]@{ Version=$Version; SelfContained=$true; Stage=$stage; Archive=$zip; SHA256=$hash; Bytes=(Get-Item -LiteralPath $zip).Length } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $projectRoot 'test-output\release-build.json') -Encoding UTF8
    Write-Output ('Release: '+$zip)
    Write-Output ('SHA256: '+$hash)
}
finally { Pop-Location }
