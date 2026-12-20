param([string]$Version = '2.8', [string]$RecorderSource = 'dist\NightReignRecorder')
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$stage = Join-Path $projectRoot ('dist\package-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach($project in @('NightReignRecorder','NightReignLauncher')) {
    $source = if($project -eq 'NightReignRecorder') { Join-Path $projectRoot $RecorderSource } else { Join-Path $projectRoot ('dist\' + $project) }
    $target = Join-Path $stage $project
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    $prefix = [regex]::Escape($project)
    $files = @(Get-ChildItem -LiteralPath $source -Recurse -File | Where-Object {
        ($_.Extension -eq '.dll' -and $_.Name -ne 'steam_api64.dll' -and $_.FullName -notmatch '[\\/]backups[\\/]|[\\/]logs[\\/]') -or
        $_.Name -eq ($project+'.exe') -or $_.Name -match ('^'+$prefix+'\.(deps|runtimeconfig)\.json$')
    })
    if(-not ($files.Name -contains ($project+'.exe'))) { throw ('Published executable missing: '+$project) }
    foreach($file in $files) {
        $relative=$file.FullName.Substring($source.Length+1)
        $destination=Join-Path $target $relative
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))|Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $destination
    }

}
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $stage 'README.md')
$notices = Join-Path $stage 'NightReignRecorder\notices'
New-Item -ItemType Directory -Path $notices -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'notices') -Filter '*-LICENSE.txt' -File | Copy-Item -Destination $notices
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
