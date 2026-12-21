<#
.SYNOPSIS
    Keeps ONE Visual Studio offline layout up to date in place (no fresh re-download).

.DESCRIPTION
    Actions (use -Action):
      Update  (default) Download the newest installer, refresh the layout in place
                        (only changed packages are downloaded), check your component
                        IDs against the new catalog, then remove old package versions.
      Check   Report which IDs in VS_Components.txt are NOT found in the layout catalog.
      Verify  Ask the installer to verify every file in the layout.
      Fix     Verify and re-download anything corrupt or missing.
      Clean   Remove old package versions left behind by earlier updates.
      Status  Show version, size, free space and pending clean-ups.

    Switches:
      -KeepVersion  Add components WITHOUT moving the layout to a newer VS version.
      -NoOptional   Skip --includeOptional (smaller layout).
      -SkipClean    Do not remove old package versions after an update.

    Files used:
      VS_Components.txt (same folder as this script) = the component list.
      $StateDir keeps logs, the downloaded installer and saved old catalogs.
#>
[CmdletBinding()]
param(
    [ValidateSet('Update', 'Check', 'Verify', 'Fix', 'Clean', 'Status')]
    [string]$Action = 'Update',

    [string]$LayoutDir = 'D:\Download\Visual',
    [string]$StateDir = 'D:\Download\VS_Layout_State',
    [string]$ComponentsFile = (Join-Path $PSScriptRoot 'VS_Components.txt'),
    [string]$BootstrapperUrl = 'https://aka.ms/vs/17/release/vs_enterprise.exe',
    [string]$Language = 'en-US',
    [int]$MinFreeGB = 30,
    [switch]$KeepVersion,
    [switch]$NoOptional,
    [switch]$SkipClean
)

$ErrorActionPreference = 'Stop'
$script:LogFile = $null
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# ----------------------------------------------------------------- logging
function Write-Log {
    param([string]$Message, [string]$Level = 'INFO')
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    switch ($Level) {
        'ERROR' { Write-Host $line -ForegroundColor Red }
        'WARN'  { Write-Host $line -ForegroundColor Yellow }
        'OK'    { Write-Host $line -ForegroundColor Green }
        default { Write-Host $line }
    }
    if ($script:LogFile) {
        [System.IO.File]::AppendAllText($script:LogFile, $line + [Environment]::NewLine, $script:Utf8NoBom)
    }
}

function Initialize-State {
    foreach ($d in @($StateDir, (Join-Path $StateDir 'logs'), (Join-Path $StateDir 'old_catalogs'), (Join-Path $StateDir 'bootstrapper'))) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
    }
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $script:LogFile = Join-Path $StateDir ('logs\VS_Layout_{0}_{1}.log' -f $Action, $stamp)
    Get-ChildItem -LiteralPath (Join-Path $StateDir 'logs') -Filter '*.log' |
        Sort-Object LastWriteTime -Descending |
        Select-Object -Skip 15 |
        Remove-Item -Force -ErrorAction SilentlyContinue
}

# --------------------------------------------------------------- components
function Read-Components {
    if (-not (Test-Path -LiteralPath $ComponentsFile)) {
        throw "Components file not found: $ComponentsFile"
    }
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $list = New-Object 'System.Collections.Generic.List[string]'
    foreach ($raw in [System.IO.File]::ReadAllLines($ComponentsFile)) {
        $line = ($raw -replace '#.*$', '').Trim()
        if ($line.Length -eq 0) { continue }
        if ($line -notmatch '^[A-Za-z0-9\.\-_;]+$') { throw "Bad component ID in $ComponentsFile : '$line'" }
        if ($seen.Add($line)) { $list.Add($line) }
    }
    if ($list.Count -eq 0) { throw "No component IDs found in $ComponentsFile" }
    foreach ($c in $list) {
        if ($c -match 'VC\.\d+\.\d+' -or $c -match 'SDK\.\d{4,}') {
            Write-Log "ID is pinned to one specific version and will not roll forward: $c" 'WARN'
        }
    }
    return ,$list.ToArray()
}

# ----------------------------------------------------------------- catalog
function Get-CatalogPath { return (Join-Path $LayoutDir 'Catalog.json') }

function Get-CatalogVersion {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $pattern1 = '"productDisplayVersion"\s*:\s*"([^"]+)"'
    $pattern2 = '"buildVersion"\s*:\s*"([^"]+)"'

    # The version info sits near the top, so read only the first part first.
    $sr = New-Object System.IO.StreamReader($Path, [System.Text.Encoding]::UTF8)
    try {
        $buf = New-Object char[] 262144
        $n = $sr.Read($buf, 0, $buf.Length)
        $head = [System.String]::new($buf, 0, $n)
    } finally { $sr.Dispose() }

    foreach ($p in @($pattern1, $pattern2)) {
        $m = [regex]::Match($head, $p)
        if ($m.Success) { return $m.Groups[1].Value }
    }
    # Fallback: scan the whole file.
    $all = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    foreach ($p in @($pattern1, $pattern2)) {
        $m = [regex]::Match($all, $p)
        if ($m.Success) { return $m.Groups[1].Value }
    }
    return 'unknown'
}

function Get-CatalogIds {
    param([string]$Path)
    $ids = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $text = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    foreach ($m in [regex]::Matches($text, '"id"\s*:\s*"([^"]+)"')) {
        [void]$ids.Add($m.Groups[1].Value)
    }
    return ,$ids
}

function Backup-Catalog {
    $cat = Get-CatalogPath
    $ver = Get-CatalogVersion $cat
    if (-not $ver) { return $null }
    $safe = $ver -replace '[^0-9A-Za-z\.\-_]', '_'
    $dest = Join-Path $StateDir ('old_catalogs\Catalog_{0}.json' -f $safe)
    if (-not (Test-Path -LiteralPath $dest)) {
        Copy-Item -LiteralPath $cat -Destination $dest
        Write-Log "Saved a copy of the current catalog (version $ver) so old packages can be cleaned later."
    }
    return $ver
}

function Test-ComponentIds {
    param([string[]]$Components)
    $cat = Get-CatalogPath
    if (-not (Test-Path -LiteralPath $cat)) {
        Write-Log 'No Catalog.json in the layout yet - nothing to check.' 'WARN'
        return
    }
    Write-Log 'Checking your component IDs against the layout catalog (takes a few seconds)...'
    $ids = Get-CatalogIds $cat
    $missing = @()
    foreach ($c in $Components) {
        $bare = ($c -split ';')[0]
        if (-not $ids.Contains($bare)) { $missing += $c }
    }
    if ($missing.Count -eq 0) {
        Write-Log ("All {0} IDs in VS_Components.txt exist in the catalog." -f $Components.Count) 'OK'
    } else {
        Write-Log ("{0} ID(s) were NOT found in the catalog (renamed or retired). Review VS_Components.txt:" -f $missing.Count) 'WARN'
        foreach ($m in $missing) { Write-Log "  missing: $m" 'WARN' }
    }
}

# ---------------------------------------------------------------- installer
function Test-DiskSpace {
    param([int]$NeededGB)
    $root = [System.IO.Path]::GetPathRoot($LayoutDir)
    if ([string]::IsNullOrEmpty($root) -or $root.StartsWith('\\')) { return }
    $free = ([System.IO.DriveInfo]$root).AvailableFreeSpace / 1GB
    Write-Log ('Free space on {0} : {1:N1} GB' -f $root, $free)
    if ($free -lt $NeededGB) {
        throw ('Only {0:N1} GB free on {1}; at least {2} GB needed. Free some space or lower -MinFreeGB.' -f $free, $root, $NeededGB)
    }
}

function Get-Bootstrapper {
    $dir = Join-Path $StateDir 'bootstrapper'
    $tmp = Join-Path $dir 'vs_enterprise.new.exe'
    $dest = Join-Path $dir 'vs_enterprise.exe'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Log "Downloading the latest installer from $BootstrapperUrl"
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    Invoke-WebRequest -Uri $BootstrapperUrl -OutFile $tmp -UseBasicParsing
    $len = (Get-Item -LiteralPath $tmp).Length
    if ($len -lt 500KB) {
        Remove-Item -LiteralPath $tmp -Force
        throw "Downloaded installer is too small ($len bytes); the download looks wrong."
    }
    $sig = Get-AuthenticodeSignature -FilePath $tmp
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Microsoft') {
        Remove-Item -LiteralPath $tmp -Force
        throw "Installer signature check failed (status: $($sig.Status)). Not running it."
    }
    Move-Item -LiteralPath $tmp -Destination $dest -Force
    Write-Log 'Installer downloaded and its Microsoft signature is valid.' 'OK'
    return $dest
}

function Get-LayoutArgs {
    param([string[]]$Components)
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('--layout "' + $LayoutDir + '"')
    foreach ($c in $Components) { [void]$sb.Append(' --add ' + $c) }
    [void]$sb.Append(' --includeRecommended')
    if (-not $NoOptional) { [void]$sb.Append(' --includeOptional') }
    [void]$sb.Append(' --lang ' + $Language)
    if ($KeepVersion) { [void]$sb.Append(' --keepLayoutVersion') }
    return $sb.ToString()
}

function Invoke-VS {
    param([string]$Exe, [string]$ArgLine)
    Write-Log ('Running {0}' -f $Exe)
    Write-Log ('Arguments: {0}' -f $ArgLine)
    $p = Start-Process -FilePath $Exe -ArgumentList $ArgLine -Wait -PassThru -NoNewWindow
    return $p.ExitCode
}

function Assert-ExitCode {
    param([int]$Code, [string]$What)
    if ($Code -eq 0) { Write-Log "$What finished OK." 'OK'; return }
    if ($Code -eq 3010) { Write-Log "$What finished OK (a reboot is suggested)." 'WARN'; return }
    throw "$What failed with exit code $Code. Installer logs are in %TEMP% (files named dd_*.log); this script's log is $script:LogFile"
}

function Get-LayoutExe {
    $exe = Join-Path $LayoutDir 'vs_enterprise.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        throw "No vs_enterprise.exe inside $LayoutDir. Run -Action Update first."
    }
    return $exe
}

# ------------------------------------------------------------------ actions
function Invoke-Clean {
    $current = Get-CatalogVersion (Get-CatalogPath)
    $olds = @(Get-ChildItem -LiteralPath (Join-Path $StateDir 'old_catalogs') -Filter 'Catalog_*.json' -ErrorAction SilentlyContinue)
    if ($olds.Count -eq 0) { Write-Log 'Nothing to clean: no older versions are recorded.'; return }
    $exe = Get-LayoutExe
    foreach ($f in $olds) {
        $v = Get-CatalogVersion $f.FullName
        if ($v -eq $current) {
            Remove-Item -LiteralPath $f.FullName -Force
            continue
        }
        Write-Log "Removing old package versions that belonged to $v ..."
        $code = Invoke-VS $exe ('--layout "{0}" --clean "{1}"' -f $LayoutDir, $f.FullName)
        if ($code -eq 0 -or $code -eq 3010) {
            Remove-Item -LiteralPath $f.FullName -Force
            Write-Log "Cleaned old packages for $v." 'OK'
        } else {
            Write-Log "Clean for $v returned exit code $code; the saved catalog is kept so you can retry with -Action Clean." 'WARN'
        }
    }
}

function Invoke-Update {
    param([string[]]$Components)
    $catalog = Get-CatalogPath
    $firstRun = -not (Test-Path -LiteralPath $catalog)

    if ($firstRun) {
        Write-Log 'No existing layout found: this will be a full first download.' 'WARN'
        Test-DiskSpace -NeededGB ([Math]::Max($MinFreeGB, 100))
        if (-not (Test-Path -LiteralPath $LayoutDir)) { New-Item -ItemType Directory -Path $LayoutDir -Force | Out-Null }
    } else {
        Test-DiskSpace -NeededGB $MinFreeGB
        $oldVersion = Backup-Catalog
        Write-Log "Current layout version: $oldVersion"
    }

    $layoutExe = Join-Path $LayoutDir 'vs_enterprise.exe'
    if ($KeepVersion -and -not $firstRun -and (Test-Path -LiteralPath $layoutExe)) {
        $exe = $layoutExe
        Write-Log 'KeepVersion: using the layout''s own installer, so the version will not change.'
    } else {
        $exe = Get-Bootstrapper
    }

    $code = Invoke-VS $exe (Get-LayoutArgs $Components)
    Assert-ExitCode $code 'Layout update'

    $newVersion = Get-CatalogVersion $catalog
    Write-Log "Layout version is now: $newVersion" 'OK'

    Test-ComponentIds $Components
    if (-not $SkipClean) { Invoke-Clean }
}

function Show-Status {
    param([string[]]$Components)
    $cat = Get-CatalogPath
    if (-not (Test-Path -LiteralPath $cat)) {
        Write-Log "No layout found at $LayoutDir (Catalog.json missing)." 'WARN'
        return
    }
    Write-Log ("Layout folder : {0}" -f $LayoutDir)
    Write-Log ("Layout version: {0}" -f (Get-CatalogVersion $cat))
    Write-Log ("Catalog dated : {0}" -f (Get-Item -LiteralPath $cat).LastWriteTime)
    Write-Log ("Components in VS_Components.txt: {0}" -f $Components.Count)
    $pending = @(Get-ChildItem -LiteralPath (Join-Path $StateDir 'old_catalogs') -Filter 'Catalog_*.json' -ErrorAction SilentlyContinue)
    Write-Log ("Old versions waiting to be cleaned: {0}" -f $pending.Count)
    $root = [System.IO.Path]::GetPathRoot($LayoutDir)
    if (-not [string]::IsNullOrEmpty($root) -and -not $root.StartsWith('\\')) {
        Write-Log ('Free space on {0} : {1:N1} GB' -f $root, (([System.IO.DriveInfo]$root).AvailableFreeSpace / 1GB))
    }
    Write-Log 'Measuring layout size (can take a minute)...'
    $bytes = [long]0
    foreach ($f in [System.IO.Directory]::EnumerateFiles($LayoutDir, '*', [System.IO.SearchOption]::AllDirectories)) {
        $bytes += (New-Object System.IO.FileInfo $f).Length
    }
    Write-Log ('Layout size   : {0:N1} GB' -f ($bytes / 1GB))
}

# --------------------------------------------------------------------- main
try {
    $LayoutDir = $LayoutDir.TrimEnd('\')
    Initialize-State
    Write-Log "Action: $Action | Layout: $LayoutDir | State: $StateDir"
    $components = Read-Components

    switch ($Action) {
        'Update' { Invoke-Update $components }
        'Check'  { Test-ComponentIds $components }
        'Verify' { Assert-ExitCode (Invoke-VS (Get-LayoutExe) ('--layout "{0}" --verify' -f $LayoutDir)) 'Verify' }
        'Fix'    { Assert-ExitCode (Invoke-VS (Get-LayoutExe) ('--layout "{0}" --fix' -f $LayoutDir)) 'Fix' }
        'Clean'  { Invoke-Clean }
        'Status' { Show-Status $components }
    }
    Write-Log 'Done.' 'OK'
    exit 0
}
catch {
    Write-Log $_.Exception.Message 'ERROR'
    exit 1
}
