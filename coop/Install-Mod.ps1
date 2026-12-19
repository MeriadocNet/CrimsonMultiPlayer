#requires -Version 7.3
<#
.SYNOPSIS
Install the packaged CrimsonCoop client, verify it, or remove only files it installed.
.EXAMPLE
pwsh -NoProfile -File .\Install-Mod.ps1 -GameDir 'D:\Games\Crimson Desert'
.EXAMPLE
pwsh -NoProfile -File .\Install-Mod.ps1 -GameDir 'D:\Games\Crimson Desert' -Update
.EXAMPLE
pwsh -NoProfile -File .\Install-Mod.ps1 -GameDir 'D:\Games\Crimson Desert\bin64' -Uninstall
#>
[CmdletBinding(PositionalBinding = $false, DefaultParameterSetName = 'Install')]
param(
    [Parameter(ParameterSetName = 'Install')]
    [Parameter(ParameterSetName = 'Update')]
    [Parameter(ParameterSetName = 'Verify')]
    [Parameter(ParameterSetName = 'Remove')]
    [string]$GameDir,
    [Parameter(ParameterSetName = 'Update', Mandatory)][switch]$Update,
    [Parameter(ParameterSetName = 'Verify', Mandatory)][switch]$Verify,
    [Parameter(ParameterSetName = 'Remove', Mandatory)][switch]$Uninstall
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw '需要 Windows 版 PowerShell 7.3 或更高版本。' }
$gameHashes = @{
    '18fe42ad4e1f592e4610755868c6d3a02cf9bc74161e5731a6d34245adacfa23' = '1.0.0.4084'
    '0b51531ccd56e3699c6aee3101171ca3379a506ed5857308c35d35fb7859fe1e' = '1.0.0.4090'
}
$loaderSha = '031a3e5576d91dce1e438d36b9a3d462c7334ab4791990a8ff1e3ddc0e132daf'
$asiSha = '__ASI_SHA256__'
$panelSha = '__PANEL_SHA256__'
$me = [Security.Principal.WindowsIdentity]::GetCurrent().User

function Get-RegularDigest([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or $item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or !$item.Length) {
        throw "需要非空的本地常规文件。$Path"
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Assert-PrivateEntry([string]$Path) {
    $acl = Get-Acl -LiteralPath $Path
    $rules = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    if (-not $rules.Count -or
        ($rules | Where-Object { $_.AccessControlType -eq 'Allow' -and $_.IdentityReference -ne $me })) {
        throw "私有目录允许其他用户访问。$Path"
    }
}

if ([string]::IsNullOrWhiteSpace($GameDir)) {
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = [Windows.Forms.FolderBrowserDialog]::new()
    try {
        $dialog.Description = '请选择 Crimson Desert 游戏目录或其中的 bin64 目录'
        $dialog.UseDescriptionForTitle = $true
        $dialog.ShowNewFolderButton = $false
        if ($dialog.ShowDialog() -ne [Windows.Forms.DialogResult]::OK) { return }
        $GameDir = $dialog.SelectedPath
    } finally { $dialog.Dispose() }
}
$directory = Get-Item -LiteralPath $GameDir -Force
if (-not $directory.PSIsContainer -or $directory.PSProvider.Name -ne 'FileSystem') { throw '请选择本地游戏目录。' }
if ($directory.Name -ne 'bin64') { $directory = Get-Item -LiteralPath (Join-Path $directory.FullName 'bin64') -Force }
if (-not $directory.PSIsContainer -or $directory.FullName -notmatch '^[A-Za-z]:\\') { throw '需要本地 bin64 目录。' }
for ($ancestor = $directory; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "游戏路径不能经过联接或符号链接。$ancestor" }
}
$bin = $directory.FullName
$game = Join-Path $bin 'CrimsonDesert.exe'
$folder = Join-Path $bin 'CrimsonCoop'
$receipt = Join-Path $folder 'installed.json'
$rootFiles = @('CrimsonCoop.asi', 'winmm.dll')
$panelFiles = @('CoopPanel.exe', 'NOTICES.txt', 'Install-Mod.ps1')
$targets = @{}
foreach ($file in $rootFiles) { $targets[$file] = Join-Path $bin $file }
foreach ($file in $panelFiles + 'coop.pair') { $targets[$file] = Join-Path $folder $file }
if (-not $Uninstall) {
    $build = $gameHashes[(Get-RegularDigest $game)]
    if (!$build) { throw '仅支持 1.0.0.4084 和 1.0.0.4090 对应的 CrimsonDesert.exe，尚未更改任何文件。' }
    Write-Host "已核对游戏版本 $build。"
}
if (-not $Verify) {
    foreach ($process in Get-Process -Name CrimsonDesert,CoopPanel -ErrorAction SilentlyContinue) {
        if ($process.Path -in $game,$targets['CoopPanel.exe']) { throw '请先关闭该游戏和联机面板。' }
    }
}

if ($Uninstall -or $Verify -or $Update) {
    $entry = Get-Item -LiteralPath $folder -Force
    if (!$entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '安装目录异常。' }
    Assert-PrivateEntry $folder
    $receiptHash = Get-RegularDigest $receipt
    if ((Get-Item -LiteralPath $receipt).Length -gt 4096) { throw '安装记录超出预期大小。' }
    $state = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json -AsHashtable
    if ($state.Format -cne 'CrimsonCoop-1' -or $state.AddedLoader -isnot [bool] -or
        $state.Files -isnot [Collections.IDictionary] -or $state.Files['winmm.dll'] -ne $loaderSha) {
        throw '安装记录无效。'
    }
    if ($Verify -and ($state.Files['CrimsonCoop.asi'] -ne $asiSha -or $state.Files['CoopPanel.exe'] -ne $panelSha)) {
        throw '已安装的 MOD 或面板与本次发布不符。'
    }
    # Only hardcoded destination paths can be removed, never a path read from the receipt.
    foreach ($file in $state.Files.Keys) {
        if (!$targets.ContainsKey($file) -or $state.Files[$file] -notmatch '\A[0-9a-f]{64}\z') { throw '安装记录无效。' }
    }
    $files = $rootFiles + $panelFiles
    # Recognize receipts from paired builds. The old file is user data now.
    # Never load, validate, replace or remove it, even if it is missing.
    if ($state.Files.Contains('coop.pair')) { $state.Files.Remove('coop.pair') }
    $owned = @()
    foreach ($file in $files) {
        if (!$state.Files.Contains($file)) { throw "安装记录缺少 $file。" }
        $path = $targets[$file]
        if ($Uninstall -and ($file -eq 'winmm.dll' -and !$state.AddedLoader -or !(Test-Path -LiteralPath $path))) { continue }
        if ((Get-RegularDigest $path) -ne $state.Files[$file]) {
            if ($Verify -or $Update) { throw "文件已更改。$path" }
            Write-Warning "保留更改过的文件。$path"
            continue
        }
        $owned += $file
    }
    if ($Verify) { Write-Host "已核对游戏及 $($owned.Count) 个安装文件。$bin"; return }
    if ($Update) {
        # Replace only verified items, with the installation receipt committed last.
        $changes = @('CoopPanel.exe','NOTICES.txt','Install-Mod.ps1','CrimsonCoop.asi')
        $source = @{}
        foreach ($file in $changes) { $source[$file] = Join-Path $PSScriptRoot $file }
        $old = @{}
        $new = @{}
        foreach ($file in $changes) {
            $old[$file] = $state.Files[$file]
            $new[$file] = Get-RegularDigest $source[$file]
        }
        if ($new['CrimsonCoop.asi'] -ne $asiSha -or $new['CoopPanel.exe'] -ne $panelSha) {
            throw '更新包文件校验失败。'
        }
        $changes = @($changes | Where-Object { $old[$_] -ne $new[$_] })
        if (!$changes.Count) { Write-Host '当前客户端已是这一版本。'; return }
        $token = [guid]::NewGuid().ToString('N')
        $applied = @()
        $tempFiles = @()
        $targets['installed.json'] = $receipt
        $old['installed.json'] = $receiptHash
        try {
            foreach ($file in $changes) {
                $tmp = Join-Path $folder "$token-$file.part"
                [IO.File]::Copy($source[$file],$tmp,$false)
                $tempFiles += $tmp
                [IO.FileInfo]::new($tmp).IsReadOnly = $false
                if ((Get-RegularDigest $tmp) -ne $new[$file]) { throw "更新文件不完整。$file" }
                $state.Files[$file] = $new[$file]
            }
            $tmp = Join-Path $folder "$token-installed.json.part"
            [IO.File]::WriteAllText($tmp,($state | ConvertTo-Json -Compress -Depth 4))
            $tempFiles += $tmp
            $new['installed.json'] = Get-RegularDigest $tmp
            foreach ($file in ($changes + 'installed.json')) {
                $tmp = Join-Path $folder "$token-$file.part"
                $prior = Join-Path $folder "$token-$file.previous"
                if ((Get-RegularDigest $targets[$file]) -ne $old[$file]) { throw "更新期间文件已改变。$file" }
                [IO.File]::Replace($tmp,$targets[$file],$prior)
                $applied = @($file) + $applied
                if ((Get-RegularDigest $targets[$file]) -ne $new[$file]) { throw "安装校验失败。$file" }
            }
        } catch {
            foreach ($file in $applied) {
                $prior = Join-Path $folder "$token-$file.previous"
                if ((Get-RegularDigest $prior) -eq $old[$file] -and
                    (Get-RegularDigest $targets[$file]) -eq $new[$file]) {
                    [IO.File]::Move($prior,$targets[$file],$true)
                }
            }
            throw
        } finally {
            foreach ($tmp in $tempFiles) { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
        }
        foreach ($file in $applied) {
            $prior = Join-Path $folder "$token-$file.previous"
            if ((Get-RegularDigest $prior) -eq $old[$file]) { [IO.File]::Delete($prior) }
        }
        Write-Host "联机 MOD 已更新。仅需服务器地址与端口即可加入。$bin"
        return
    }
    foreach ($file in $owned) {
        if ($file -eq 'winmm.dll' -and (Get-ChildItem -LiteralPath $bin -Force | Where-Object {
                $_.Extension -eq '.asi' -or $_.Name -in 'scripts','plugins' })) {
            Write-Warning '发现其他插件或插件目录，保留可能共用的 winmm.dll。'
            continue
        }
        if ((Get-RegularDigest $targets[$file]) -ne $state.Files[$file]) { throw '卸载期间文件已改变，停止操作。' }
        [IO.File]::Delete($targets[$file])
    }
    if ((Get-RegularDigest $receipt) -ne $receiptHash) { throw '卸载期间安装记录已改变。' }
    [IO.File]::Delete($receipt)
    if (!(Get-ChildItem -LiteralPath $folder -Force)) { [IO.Directory]::Delete($folder, $false) }
    Write-Host "卸载完成。未删除额外文件或安装前已有的加载器。$bin"
    return
}

if ((Test-Path -LiteralPath $folder) -or (Test-Path -LiteralPath $targets['CrimsonCoop.asi'])) {
    throw '已存在 CrimsonCoop 目录或 ASI，未覆盖。请先核实原有安装。'
}
$addLoader = !(Test-Path -LiteralPath $targets['winmm.dll'])
if (!$addLoader -and (Get-RegularDigest $targets['winmm.dll']) -ne $loaderSha) { throw '现有 winmm.dll 与 9.7.4 加载器不符，未覆盖。' }
$files = $rootFiles + $panelFiles
$source = @{}
foreach ($file in $files) { $source[$file] = Join-Path $PSScriptRoot $file }
$hashes = @{}
foreach ($file in $files) { $hashes[$file] = Get-RegularDigest $source[$file] }
if ($hashes['winmm.dll'] -ne $loaderSha) { throw '安装包内 winmm.dll 哈希不符。' }
if ($hashes['CrimsonCoop.asi'] -ne $asiSha -or $hashes['CoopPanel.exe'] -ne $panelSha) {
    throw '安装包内 MOD 或面板与本次发布的 SHA-256 不符，请核对完整客户端包。'
}

$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
    $me, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
$stage = Join-Path $bin ('.CrimsonCoop-' + [guid]::NewGuid().ToString('N'))
[IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($stage), $acl)
$created = @{}
$published = $false
try {
    Assert-PrivateEntry $stage
    foreach ($file in $files) {
        if ($file -eq 'winmm.dll' -and !$addLoader) { continue }
        $name = if ($file -in $rootFiles) { "$file.part" } else { $file }
        $dest = Join-Path $stage $name
        [IO.File]::Copy($source[$file], $dest, $false)
        $created[$file] = $dest
        [IO.FileInfo]::new($dest).IsReadOnly = $false
        if ((Get-RegularDigest $dest) -ne $hashes[$file]) { throw "复制后校验失败。$file" }
    }
    $record = @{ Format='CrimsonCoop-1'; AddedLoader=$addLoader; Files=$hashes } | ConvertTo-Json -Compress
    $recordPath = Join-Path $stage 'installed.json'
    [IO.File]::WriteAllText($recordPath, $record)
    $created['installed.json'] = $recordPath
    [IO.Directory]::Move($stage, $folder)
    $published = $true
    foreach ($file in @($created.Keys)) { $created[$file] = Join-Path $folder (Split-Path -Leaf $created[$file]) }
    foreach ($file in $rootFiles) {
        if (!$created.ContainsKey($file)) { continue }
        [IO.File]::Move($created[$file], $targets[$file], $false)
        $created[$file] = $targets[$file]
    }
    foreach ($file in $files) {
        if ((Get-RegularDigest $targets[$file]) -ne $hashes[$file]) { throw "安装后校验失败。$file" }
    }
} catch {
    # Roll back only files this attempt created. Never recurse into an installation directory.
    foreach ($file in $created.Keys) {
        $path = $created[$file]
        if ($file -in $rootFiles -and $path -eq $targets[$file] -and (Get-RegularDigest $path) -ne $hashes[$file]) {
            Write-Warning "安装中途文件已更改，予以保留。$path"
            continue
        }
        [IO.File]::Delete($path)
    }
    $cleanup = if ($published) { $folder } else { $stage }
    if (!(Get-ChildItem -LiteralPath $cleanup -Force)) { [IO.Directory]::Delete($cleanup, $false) }
    throw
}
Write-Host "已安装并校验 CrimsonCoop。请从 Steam 正常启动游戏。$bin"
Write-Host '加入游戏仅需服务器地址与端口，无需配对文件。'
