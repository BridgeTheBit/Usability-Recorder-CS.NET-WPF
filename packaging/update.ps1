param([Parameter(Mandatory=$true)][string]$Zip,[Parameter(Mandatory=$true)][string]$App,[Parameter(Mandatory=$true)][int]$ParentPid)
$ErrorActionPreference = 'Stop'
$stage = Join-Path $env:TEMP ('AtlasStage-' + [guid]::NewGuid().ToString('N'))
$backup = Join-Path $env:TEMP ('AtlasBackup-' + [guid]::NewGuid().ToString('N'))
try {
    Expand-Archive -LiteralPath $Zip -DestinationPath $stage -Force
    $newApp = Join-Path $stage 'Atlas.exe'
    if (-not (Test-Path $newApp)) { throw 'Portable archive has no Atlas.exe.' }
    try { Wait-Process -Id $ParentPid -Timeout 60 -ErrorAction Stop } catch { if (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) { throw 'Atlas did not exit.' } }
    New-Item -ItemType Directory -Path $backup | Out-Null
    $files = @(Get-ChildItem -LiteralPath $App -Force | Where-Object { $_.Name -ne 'data' })
    foreach ($file in $files) { Move-Item -LiteralPath $file.FullName -Destination $backup -Force }
    try {
        Get-ChildItem -LiteralPath $stage -Force | ForEach-Object { Move-Item -LiteralPath $_.FullName -Destination $App -Force }
        Start-Process -FilePath (Join-Path $App 'Atlas.exe')
        Remove-Item -LiteralPath $backup -Recurse -Force
    } catch {
        Get-ChildItem -LiteralPath $App -Force | Where-Object { $_.Name -ne 'data' } | Remove-Item -Recurse -Force
        Get-ChildItem -LiteralPath $backup -Force | Move-Item -Destination $App -Force
        throw
    }
} catch {
    $_ | Out-File -FilePath (Join-Path $env:TEMP 'AtlasUpdateError.log') -Append
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
