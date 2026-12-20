param([string]$ExecutablePath='')
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if($ExecutablePath -eq '') { $ExecutablePath = Join-Path $projectRoot 'dist\NightReignRecorder\NightReignRecorder.exe' }
$guiData = Join-Path $projectRoot ('test-output\gui-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($guiData) | Out-Null
[IO.File]::WriteAllText((Join-Path $guiData 'config.json'), '{"Hotkey":135,"Modifiers":7,"EnableSteamIpcOnStart":false,"Tencent":{"DocumentUrl":""}}', [Text.UTF8Encoding]::new($false))
$process = Start-Process -FilePath $ExecutablePath -ArgumentList @('--smoke-test','--data-dir',('"'+$guiData+'"')) -WindowStyle Hidden -PassThru
if(-not $process.WaitForExit(25000)) { throw ('GUI test still running; process ID '+$process.Id) }
$result = Get-Content -LiteralPath (Join-Path $guiData 'gui-smoke-result.txt') -Raw
Write-Output $result
if($process.ExitCode -ne 0 -or -not $result.StartsWith('PASS:')) { throw 'GUI test failed.' }
Write-Output ('Screenshot: '+(Join-Path $guiData 'gui-smoke.png'))
