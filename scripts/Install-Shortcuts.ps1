$ErrorActionPreference = 'Stop'
$launcher = Join-Path $PSScriptRoot 'NightReignLauncher\NightReignLauncher.exe'
if(-not (Test-Path -LiteralPath $launcher)) { throw 'Please extract the entire release ZIP first.' }
$desktop = [Environment]::GetFolderPath('Desktop')
foreach($entry in @(
    @{ Name='黑夜君临队友记录.lnk'; Option='--create-recorder-shortcut' },
    @{ Name='黑夜君临一键启动.lnk'; Option='--create-shortcut' }
)) {
    $path = Join-Path $desktop $entry.Name
    $process = Start-Process -FilePath $launcher -ArgumentList @($entry.Option,('"'+$path+'"')) -WindowStyle Hidden -PassThru
    if(-not $process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw ('Shortcut creation failed: '+$path) }
    Get-Item -LiteralPath $path | Select-Object FullName,Length
}
