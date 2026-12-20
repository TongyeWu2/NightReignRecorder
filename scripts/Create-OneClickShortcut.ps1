$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$launcher = Join-Path $projectRoot 'dist\NightReignLauncher\NightReignLauncher.exe'
if(-not (Test-Path -LiteralPath $launcher)) { throw 'Build NightReignLauncher before creating the shortcut.' }
$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktop '黑夜君临一键启动.lnk'
$p = Start-Process -FilePath $launcher -ArgumentList @('--create-shortcut',('"'+$shortcutPath+'"')) -WindowStyle Hidden -PassThru
if(-not $p.WaitForExit(10000)) { throw 'Shortcut creation timed out.' }
if($p.ExitCode -ne 0) {
    if(Test-Path -LiteralPath ($shortcutPath+'.error.txt')) { Get-Content -LiteralPath ($shortcutPath+'.error.txt') | Write-Output }
    throw 'Shortcut creation or read-back verification failed.'
}
Get-Item -LiteralPath $shortcutPath | Select-Object FullName,Length
