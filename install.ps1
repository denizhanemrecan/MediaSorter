param([switch]$Uninstall)

$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\MediaSorter'
$shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'MediaSorter.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'MediaSorter.lnk')
)

Get-Process MediaSorter -ErrorAction SilentlyContinue | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(5000) | Out-Null }

if ($Uninstall) {
    Unregister-ScheduledTask -TaskName "MediaSorter inbox ($env:USERNAME)" -Confirm:$false -ErrorAction SilentlyContinue
    $shortcuts | Where-Object { Test-Path $_ } | Remove-Item -Force
    if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force }
    Write-Host 'MediaSorter removed.'
    $people = Join-Path $env:LOCALAPPDATA 'MediaSorter\people'
    if (Test-Path $people) { Write-Host "Saved faces and names are still in $people. Delete that folder if you don't need them." }
    return
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET 8 SDK not found. Install it with: winget install Microsoft.DotNet.SDK.8'
}

$root = $PSScriptRoot
if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force }
dotnet publish (Join-Path $root 'src\MediaSorter.App') -c Release -r win-x64 --self-contained false -o $installDir -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publishing the app failed.' }
dotnet publish (Join-Path $root 'src\MediaSorter.Cli') -c Release -r win-x64 --self-contained false -o (Join-Path $installDir 'cli') -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publishing the CLI failed.' }
Remove-Item (Join-Path $installDir 'cli\faces') -Recurse

$exe = Join-Path $installDir 'MediaSorter.exe'
$shell = New-Object -ComObject WScript.Shell
foreach ($path in $shortcuts) {
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $installDir
    $link.IconLocation = "$exe,0"
    $link.Description = 'Sort photos and videos by date, recover broken files'
    $link.Save()
}

Write-Host "Installed to $installDir"
Write-Host 'Shortcuts: Desktop and Start menu (MediaSorter)'
if (-not (Get-Command ffmpeg -ErrorAction SilentlyContinue) -and
    -not (Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Packages') -Filter '*FFmpeg*' -Directory -ErrorAction SilentlyContinue)) {
    Write-Warning 'ffmpeg not found: photo verification and recovery need it. Install with: winget install Gyan.FFmpeg'
}
