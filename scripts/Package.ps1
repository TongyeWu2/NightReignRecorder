param([string]$Version = '2.5', [string]$RecorderSource = 'dist\NightReignRecorder')
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$stage = Join-Path $projectRoot ('dist\package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach($project in @('NightReignRecorder','NightReignLauncher')) {
    $source = if($project -eq 'NightReignRecorder') { Join-Path $projectRoot $RecorderSource } else { Join-Path $projectRoot ('dist\' + $project) }
    $target = Join-Path $stage $project
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    $prefix = [regex]::Escape($project)
    $files = @(Get-ChildItem -LiteralPath $source -File | Where-Object { $_.Name -match ('^' + $prefix + '(\.Core)?\.(exe|dll|pdb|deps\.json|runtimeconfig\.json)$') })
    if(-not ($files.Name -contains ($project + '.exe'))) { throw ('Published executable missing: ' + $project) }
    foreach($file in $files) { Copy-Item -LiteralPath $file.FullName -Destination $target }
}
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $stage 'README.md')
$notices = Join-Path $stage 'NightReignRecorder\notices'
New-Item -ItemType Directory -Path $notices -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'notices\NEA-LICENSE.txt') -Destination $notices
$zip = Join-Path $projectRoot ('dist\NightReignRecorder-V' + $Version + '-Windows-x64.zip')
Compress-Archive -LiteralPath @((Join-Path $stage 'NightReignRecorder'),(Join-Path $stage 'NightReignLauncher'),(Join-Path $stage 'README.md')) -DestinationPath $zip -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $private = @($archive.Entries | Where-Object { $_.FullName -match '(^|/|\\)(config|blacklist|encounters|profile-cache|session-state)\.json|credentials|(^|/|\\)logs(/|\\)' })
    if($private.Count -gt 0) { throw 'Private data was found in package.' }
    Write-Output ('PASS: Clean package, ' + $archive.Entries.Count + ' entries; no settings, history, blacklist, logs or credentials.')
}
finally { $archive.Dispose() }
Write-Output $zip
