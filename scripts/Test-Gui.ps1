param([string]$ExecutablePath='')
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if($ExecutablePath -eq '') { $ExecutablePath = Join-Path $projectRoot 'dist\NightReignRecorder\NightReignRecorder.exe' }
$guiData = Join-Path $projectRoot ('test-output\gui-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($guiData) | Out-Null
[IO.File]::WriteAllText((Join-Path $guiData 'config.json'), '{"Hotkey":135,"Modifiers":7,"EnableSteamIpcOnStart":false,"Tencent":{"DocumentUrl":""}}', [Text.UTF8Encoding]::new($false))
$hasher=[Security.Cryptography.SHA256]::Create()
try{$mutexBytes=$hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($guiData.ToUpperInvariant()))}finally{$hasher.Dispose()}
$releasedName="Local\NightReignRecorder-"+[BitConverter]::ToString($mutexBytes).Replace('-','').Substring(0,16)
# A released update-runner handle must not prevent the recorder from starting.
$releasedMutex=[Threading.Mutex]::new($false,$releasedName)
$process = Start-Process -FilePath $ExecutablePath -ArgumentList @('--smoke-test','--data-dir',('"'+$guiData+'"')) -WindowStyle Hidden -PassThru
if(-not $process.WaitForExit(25000)) { throw ('GUI test still running; process ID '+$process.Id) }
$releasedMutex.Dispose()
$result = Get-Content -LiteralPath (Join-Path $guiData 'gui-smoke-result.txt') -Raw
Write-Output $result
if($process.ExitCode -ne 0 -or -not $result.StartsWith('PASS:')) { throw 'GUI test failed.' }
Write-Output ('Screenshot: '+(Join-Path $guiData 'gui-smoke.png'))
