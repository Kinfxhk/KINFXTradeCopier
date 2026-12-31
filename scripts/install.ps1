# Windows PowerShell 5.1 or PowerShell 7
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Remove,
    [string]$NinjaDocs = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'NinjaTrader 8')
)
$ErrorActionPreference = 'Stop'

function Get-Sha256 {
    param([Parameter(Mandatory = $true)][string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            return [System.BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

$root = (Resolve-Path -LiteralPath $NinjaDocs).ProviderPath
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\AddOns\KINFXTradeCopier.cs'
$custom = Join-Path $root 'bin\Custom'
$dir = Join-Path $custom 'AddOns'
$target = Join-Path $dir 'KINFXTradeCopier.cs'
$backupDir = Join-Path $root 'KINFX-backups'
if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
    throw "Missing $dir. Start NinjaTrader once or specify -NinjaDocs."
}
$exists = Test-Path -LiteralPath $target -PathType Leaf
if ($Remove -and -not $exists) { Write-Host 'Nothing to remove.'; return }
if (-not $Remove) {
    $duplicates = @(Get-ChildItem -LiteralPath $custom -Recurse -Filter '*.cs' -File -Force |
        Where-Object { $_.FullName -ne $target -and
            (Select-String -LiteralPath $_.FullName -Pattern '^\s*namespace\s+NinjaTrader\.NinjaScript\.AddOns\.Kinfx\b' -Quiet) })
    if ($duplicates.Count) { throw ("Duplicate KINFX source under bin\Custom: " + ($duplicates.FullName -join ', ')) }
    $expected = Get-Sha256 $source
    $action = "Install KINFX Trade Copier (SHA256 $expected)"
} else {
    $action = 'Back up and remove KINFX Trade Copier'
}
if (-not $PSCmdlet.ShouldProcess($target, $action)) { return }

$id = [guid]::NewGuid().ToString('N')
$temp = Join-Path $dir ("KINFXTradeCopier.$id.tmp")
$backup = Join-Path $backupDir ("KINFXTradeCopier." + (Get-Date -Format yyyyMMdd-HHmmss) + "-$id.cs.bak")
$replaced = Join-Path $dir ("KINFXTradeCopier.$id.replaced.tmp")
$installed = $false
try {
    if ($exists) {
        [IO.Directory]::CreateDirectory($backupDir) | Out-Null
        [IO.File]::Copy($target, $backup, $false)
        $previous = Get-Sha256 $target
        if ((Get-Sha256 $backup) -ne $previous) { throw 'Backup verification failed.' }
        Write-Host "Backup $backup"
    }
    if ($Remove) {
        [IO.File]::Delete($target)
        Write-Host 'Removed. Press F5 in the NinjaScript Editor. Settings are preserved.'
        return
    }
    [IO.File]::Copy($source, $temp, $false)
    if ((Get-Sha256 $temp) -ne $expected) { throw 'Staged source hash mismatch.' }
    if ($exists) {
        if ((Get-Sha256 $target) -ne $previous) { throw 'Installed source changed during backup.' }
        [IO.File]::Replace($temp, $target, $replaced)
    } else {
        [IO.File]::Move($temp, $target)
    }
    $installed = $true
    if ((Get-Sha256 $target) -ne $expected) { throw 'Installed source hash mismatch.' }
    Write-Host "Installed $target"
    Write-Host "SHA256 $expected"
    Write-Host 'Press F5 in the NinjaScript Editor, then open New > KINFX Trade Copier.'
} catch {
    if ($installed) {
        if ($exists) {
            [IO.File]::Copy($backup, $temp, $false)
            if ([IO.File]::Exists($target)) { [IO.File]::Replace($temp, $target, $replaced + ".failed") }
            else { [IO.File]::Move($temp, $target) }
            if ((Get-Sha256 $target) -ne $previous) {
                throw "Restore verification failed. Backup retained at $backup"
            }
        } else {
            [IO.File]::Delete($target)
        }
    }
    throw
} finally {
    foreach ($path in @($temp, $replaced, ($replaced + '.failed'))) {
        if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
    }
}
