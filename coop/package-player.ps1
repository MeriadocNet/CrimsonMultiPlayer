#requires -Version 7.3
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$revision = '2371474f65b2571739c75b9e3cb29c81d6bd273e'
$cdmpHash = ((Get-Content -LiteralPath "$PSScriptRoot\GuestKit\manifest.sha256" -First 1) -split '  ')[0]
if ($cdmpHash -cnotmatch '^[0-9A-F]{64}$') { throw 'Invalid GuestKit build receipt' }
$loaderHash = '031A3E5576D91DCE1E438D36B9A3D462C7334AB4791990A8FF1E3DDC0E132DAF'
$name = 'CrimsonCoop-4090-Player.zip'

if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'The package root must be a local project directory, not a link'
}

function Get-PackagePath([string]$Relative, [switch]$Directory) {
    $path = $root
    foreach ($part in $Relative.Split('/')) {
        if ($part -notmatch '^[a-zA-Z0-9_.-]+$' -or $part -in '.', '..') { throw 'Invalid package input' }
        $path = Join-Path $path $part
        $info = Get-Item -LiteralPath $path -Force
        if ($info.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link in $Relative" }
    }
    if ($info.PSIsContainer -ne $Directory.IsPresent -or (!$Directory -and $info.LinkType -eq 'HardLink')) {
        throw "Unexpected input type for $Relative"
    }
    return $path
}

function Get-StreamDigest([IO.Stream]$Stream) {
    try { return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Stream)) }
    finally { $Stream.Dispose() }
}

# Only the listed files can enter the package. In particular, never enumerate
# a player profile, installation, private folder, credentials or working copy.
$files = [ordered]@{}
foreach ($item in 'mod_profile.py','player.py','player_files.py','player_sync.py','player_slots.py',
                  'isolation.py','winhost.py','coop_gameplay.py','host_log.py') {
    $files["Source/$item"] = Get-PackagePath $item
}
$files['Source/tools/package_mod_runtime.py'] = Get-PackagePath 'tools/package_mod_runtime.py'
$files['Source/tools/blank_slots4090.py'] = Get-PackagePath 'tools/blank_slots4090.py'
$files['Source/steam_slots.py'] = Get-PackagePath 'steam_slots.py'
$files['Source/mod-runtime.zip'] = Get-PackagePath '.work/mod-runtime.zip'
foreach ($item in 'cdmp.asi','winmm.dll','manifest.sha256','LICENSE','CREDITS.md','PRIVACY.md','THIRD-PARTY-NOTICES.txt') {
    $files["coop/GuestKit/$item"] = Get-PackagePath "coop/GuestKit/$item"
}
$installManifest = Get-Content -LiteralPath (Get-PackagePath 'dist/Coop/SHA256SUMS.txt')
foreach ($item in 'CoopPanel.exe','CrimsonCoop.asi','winmm.dll','Install-Mod.ps1','NOTICES.txt') {
    $path = Get-PackagePath "dist/Coop/Client/$item"
    $expected = (Get-FileHash -LiteralPath $path).Hash + "  dist\Coop\Client\$item"
    if ($expected -notin $installManifest) { throw "Rebuild the installer before packaging $item" }
    $files["Install/$item"] = $path
}
# Keep the ASI and its matching menu/pipe implementation rebuildable. Never
# include build trees, per-user settings, logs, caches or a local NuGet source.
$sources = [ordered]@{
    Native = @('CMakeLists.txt','Plugin.cpp','Beacon.cpp','Beacon.h','Camera.cpp','Camera.h',
               'RosterHud.cpp','RosterHud.h','Telemetry.cpp','Telemetry.h','cdmp_plugin.h',
               'WorldLink.cpp','WorldLink.h','Tests.cpp','WorldLinkTests.cpp',
               'TitleJoin.h','TitleJoin.cpp','TitleJoinTests.cpp','SteamBoot.inl')
    Panel = @('CoopPanel.csproj','Bridge.cs','Favorites.cs','GameSurface.cs','Layout.cs','Program.cs','Radar.cs',
              'ModRuntime.cs','SteamModeForm.cs','SteamBoot.cs','StoryMigration.cs')
    Journal = @('Journal.csproj','MainJournal.cs')
    Common = @('CoopCommon.csproj','Protocol.cs','Session.cs','WorldSession.cs')
}
foreach ($folder in $sources.Keys) {
    foreach ($item in $sources[$folder]) {
        $files["Source/coop/$folder/$item"] = Get-PackagePath "coop/$folder/$item"
    }
}
foreach ($item in 'Directory.Build.props','global.json') {
    $files["Source/coop/$item"] = Get-PackagePath "coop/$item"
}
$files['Source/coop/HostKit/build.ps1'] = Get-PackagePath 'coop/HostKit/build.ps1'
foreach ($item in 'prepare.py','combat.py','relay8.py','puppets.py','mesh.h','mesh_loop.inl',
                   'exploration.h','party_model.inl','exploration.h','party_model.inl','exploration.h','party_model.inl','exploration.h','party_model.inl','host_world.inl','puppet_disconnect.inl','puppet_slots.inl','test_mesh.cpp',
                   'test_puppets.cpp','test_puppets.py','CMakeLists.txt') {
    $files["Source/coop/HostKit/multi/$item"] = Get-PackagePath "coop/HostKit/multi/$item"
}
# cdmp_plugin.h refers to ../GameKit/LICENSE. Keep this relative path intact.
foreach ($item in 'LICENSE','CREDITS.md','THIRD-PARTY-NOTICES.txt') {
    $files["Source/coop/GameKit/$item"] = $files["coop/GuestKit/$item"]
}
$native = [IO.File]::ReadAllText($files['Source/coop/Native/CMakeLists.txt'])
foreach ($match in [regex]::Matches($native, '[\w./-]+\.cpp\b')) {
    if ($match.Value -cnotin $sources.Native) { throw "Unlisted CMake source: $($match.Value)" }
}
foreach ($item in $sources.Native) {
    $code = [IO.File]::ReadAllText($files["Source/coop/Native/$item"])
    foreach ($match in [regex]::Matches($code, '(?m)^\s*#\s*include\s*"([^"]+)"')) {
        if ($match.Groups[1].Value -cnotin $sources.Native) { throw "Unlisted header in $item" }
    }
}
& "$PSScriptRoot/Setup/build.ps1"
$files['CrimsonMultiPlayer-4090-DMM-Setup.exe'] = Get-PackagePath 'dist/Coop/CrimsonMultiPlayer-4090-DMM-Setup.exe'
foreach ($item in 'Setup.cs','Checks.cs','build.ps1') {
    $files["Source/Setup/$item"] = Get-PackagePath "coop/Setup/$item"
}
$files['docs/players.md'] = Get-PackagePath 'docs/steam-mod4090.md'
foreach ($item in 'docs/coop-menu-4090.png','docs/coop-roster-4090.png') {
    $files[$item] = Get-PackagePath $item
}
$kit = Get-Content -LiteralPath $files['coop/GuestKit/manifest.sha256']
if ($kit.Count -ne 2 -or "$cdmpHash  cdmp.asi" -notin $kit -or "$loaderHash  winmm.dll" -notin $kit) {
    throw 'Unexpected GuestKit manifest'
}

$dist = Get-PackagePath 'dist/Coop' -Directory
$repo = Get-PackagePath '.work/cdmp-4090' -Directory
$work = Get-PackagePath '.work' -Directory
$stage = Join-Path $work ('package-player-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $stage)
$archive = Join-Path $stage $name
$source = Join-Path $stage 'CDMP-0.5.115-source.zip'
# All upstream compilation units and the CMake build. Do not include the
# unrelated launcher, deployment configs, research data, binaries or images.
$sourcePaths = @('CMakeLists.txt','LICENSE','CREDITS.md','PRIVACY.md','THIRD-PARTY-NOTICES.txt','README.md',
                 'cmake','include','src','examples/hello_plugin','tests','scripts/build.ps1','tools/capture_smoke',
                 'tools/dx12_test','tools/host','tools/peer_sim','tools/plugin_smoke','tools/probe','tools/relay',
                 'third_party/ultimate-asi-loader/LICENSE','third_party/ultimate-asi-loader/README.md')
$expectedSource = @(git -C $repo ls-tree -r --name-only $revision -- @sourcePaths)
if ($expectedSource.Count -ne 197) { throw 'Unexpected number of tracked source files' }
git -C $repo archive --format=zip "--output=$source" $revision -- @sourcePaths
$srcZip = [IO.Compression.ZipFile]::OpenRead($source)
try {
    $included = foreach ($entry in $srcZip.Entries) {
        if (!$entry.Name) { continue }
        if ($entry.FullName -notmatch '^(?!.*(?:^|/)\.)[A-Za-z0-9_./-]+$' -or
            $entry.Name -notmatch '^(LICENSE|.+\.(md|txt|h|inc|cpp|in|ps1))$') {
            throw 'Unexpected content in the source archive'
        }
        $entry.FullName
    }
    if (Compare-Object $expectedSource $included -CaseSensitive) { throw 'Source tree mismatch' }
    foreach ($item in 'LICENSE','CREDITS.md','PRIVACY.md','THIRD-PARTY-NOTICES.txt','include/cdmp_plugin.h') {
        $reader = [IO.StreamReader]::new($srcZip.GetEntry($item).Open())
        try { $original = $reader.ReadToEnd().Replace("`r","") } finally { $reader.Dispose() }
        if ($item -eq 'include/cdmp_plugin.h') {
            $header = [IO.File]::ReadAllText($files['Source/coop/Native/cdmp_plugin.h']).Replace("`r","")
            if (!$header.StartsWith('/* SPDX-License-Identifier: GPL-3.0-only') -or
                !$header.EndsWith($original, [StringComparison]::Ordinal)) {
                throw 'CDMP API header does not match the pinned upstream with its license attribution'
            }
        } elseif ($original -cne [IO.File]::ReadAllText($files["coop/GuestKit/$item"]).Replace("`r","")) {
            throw "CDMP notice differs from the pinned source: $item"
        }
    }
} finally { $srcZip.Dispose() }
$files['Source/CDMP-0.5.115-source.zip'] = $source
$sourceHash = (Get-FileHash -LiteralPath $source).Hash
$readme = @"
红色沙漠 · 4090 联机客户端

运行环境
  Windows 10 / 11 x64，正版 Steam 游戏 1.0.0.4090，已登录的 Steam 桌面客户端。
  存档运行库和访客组件内置于 MOD，玩家无需安装 Python 或打开联机启动器。
  退出游戏和联机面板。双击 CrimsonMultiPlayer-4090-DMM-Setup.exe，确认 Steam 游戏目录后点击「安装」。
  已装旧版时点「更新」。卸载时双击同一工具并选择「卸载」。无需安装 PowerShell 7。
  在 Steam 库启动游戏。单人游戏保留普通配置，60 秒无操作默认进入单人。
  多人联机先关闭本游戏的 Steam 云同步，填写服务器和昵称，勾选确认，再点击「多人联机」。
  新版隐藏主机支持配置最多十六个玩家席位。所有参与者都要更新 MOD。
  默认服务器 crimson.meriadoc.net:31337，TCP 与 UDP 同端口。同一电脑上请固定昵称。
  默认服务器为新角色提供初始存档。识别主菜单后自动连接大厅并请求「继续」。也可按 F8 点击「连接大厅」。
  MOD 会备份并临时切换个人槽位。正常退出后等待单人档恢复与联机进度回传，再次启动前不要开启云同步。
  右侧中央半透明列表显示在线玩家和延迟。F8 切换菜单，F9 发起集合。
  多人请等「角色状态已同步」。状态解读见 docs/players.md。
  正常退出后，已写盘的完整进度有变化时另存至 MOD 独立加密恢复槽并回传。未落盘的进度无法保留。
  等待回传结束。如上次回传失败，可在模式选择时点击「补传」。
  证书变化时请先与服主核实。不要向他人发送运行后的工作目录或本机玩家资料。此发行包不含游戏、密钥或存档。

构建与来源
  Source 中提供存档模块源码和对应的 mod-runtime.zip。Install 中的 CrimsonCoop.asi 与 CoopPanel.exe 配套使用。
  Source/coop/Native 包含联机插件、游戏内小队列表及离线测试的源码。
  Source/coop/Panel 和 Common 包含交互菜单和协议源码。运行库与加载器许可见 Install/NOTICES.txt。
  cdmp_plugin.h 为上游公开 API 头文件，保留来源并补充署名。GPL-3.0-only 全文见 Source/coop/GameKit/LICENSE。
  在解压目录的 PowerShell 中重建本项目客户端。下列命令不启动游戏，也不修改已安装的 MOD。
  原生插件需要 Visual Studio 2022 C++ x64 工具链、Windows SDK 和 CMake 3.23 或更高版本。
    Set-Location .\Source\coop
    cmake -S Native -B build -G "Visual Studio 17 2022" -A x64
    cmake --build build --config Release --parallel 4
    ctest --test-dir build -C Release --output-on-failure
  产物是 build\Release\CrimsonCoop.asi。面板另需 .NET 10 SDK，并可从 NuGet 还原 10.0.16 运行时。
    dotnet publish Panel -c Release -r win-x64 --self-contained true -o build\Panel -p:ModRuntimePath=../../mod-runtime.zip -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false
  产物是 build\Panel\CoopPanel.exe。不同工具链的二进制摘要可能不同，随包安装器只接受本次发布的文件。

  coop/GuestKit 中的 CDMP 0.5.115 基于上游源码和本包的访客改动构建，采用 GNU GPL v3。
  上游 https://github.com/itschaoticdev/cdmp/tree/$revision
  上游源码 Source/CDMP-0.5.115-source.zip
  改动与构建脚本 Source/coop/HostKit/build.ps1。访客在主机角色出现前不绘制其地图标记，
  并在符合入场、数据有效性和时效条件时，仅以主机的实际位置确认敌人同步区域。
  源码包 SHA-256  $sourceHash
  cdmp.asi SHA-256  $cdmpHash
  构建标识 2371474f，DIRTY=1，Windows x64 RelWithDebInfo。上游 README 中的旧游戏版本说明不适用于此包。
  请在解压目录另开 PowerShell，安装 Git、Visual Studio 2022 C++ x64 工具链及 CMake 3.28 或更高版本。
    .\Source\coop\HostKit\build.ps1 -Target Guest -PrepareOnly
  脚本用 Python 3.11+ 应用 multi 中的多角色、网络和战斗适配。切换到最后输出的 src 目录，再运行下列命令。
    cmake -S . -B build -G "Visual Studio 17 2022" -A x64
    cmake --build build --config RelWithDebInfo --target cdmp_mod --parallel 4
  CMake 首次配置将下载 Dear ImGui v1.92.9b 与 SafetyHook v0.7.0 及其依赖。
  产物是 build\bin\RelWithDebInfo\cdmp.asi。解压的上游源码没有 Git 历史，构建标识可能不同。
  若需保留提交标识，请将上游仓库检出到 Source\.work\cdmp-4090 并先将上游源码 ZIP 移出 Source，
  再执行相同的 -PrepareOnly 命令。脚本会从该仓库复制固定提交，在独立副本中应用同一组改动。
  Ultimate ASI Loader 9.7.4 采用 MIT 许可。详细许可、作者与隐私说明见 coop/GuestKit。
"@
$readmePath = Join-Path $stage 'README.txt'
[IO.File]::WriteAllText($readmePath, $readme, [Text.UTF8Encoding]::new($true))
$files['README.txt'] = $readmePath

$digests = @{}
foreach ($item in $files.Keys) {
    $path = $files[$item]
    $digests[$item] = (Get-FileHash -LiteralPath $path).Hash
    if ($item -match '\.(cmd|py|md|ps1|txt|cpp|h|inl|cs|csproj|props|json)$' -or $item.EndsWith('/LICENSE')) {
        $text = [IO.File]::ReadAllText($path)
        if ($text -match '(?i)-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|"Key"\s*:\s*"[0-9a-f]{64}"|[A-Z]:\\Users\\(?!Public\\)|\b7656119[0-9]{10}\b') {
            throw "Private material in $item. Not packaging."
        }
        if ($item.StartsWith('Source/coop/') -and $text -match '(?i)\b[A-Z]:[\\/]|\\\\[\w-]+\\') {
            throw "Machine-specific path in $item. Not packaging."
        }
    }
}
if ($digests['coop/GuestKit/cdmp.asi'] -ne $cdmpHash -or $digests['coop/GuestKit/winmm.dll'] -ne $loaderHash -or
    $digests['Install/winmm.dll'] -ne $loaderHash) { throw 'Unexpected binary in the player kit' }
$zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($item in $files.Keys) {
        $entry = $zip.CreateEntry($item)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        $inputFile = [IO.File]::OpenRead($files[$item])
        try {
            $outputFile = $entry.Open()
            try { $inputFile.CopyTo($outputFile) } finally { $outputFile.Dispose() }
        } finally { $inputFile.Dispose() }
    }
} finally { $zip.Dispose() }
$check = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    if ($check.Entries.Count -ne $files.Count) { throw 'Package file count mismatch' }
    foreach ($item in $files.Keys) {
        if ((Get-StreamDigest ($check.GetEntry($item).Open())) -ne $digests[$item]) {
            throw "Package verification failed for $item"
        }
    }
} finally { $check.Dispose() }

$hash = (Get-FileHash -LiteralPath $archive).Hash
[IO.File]::WriteAllText("$archive.sha256", "$hash  $name" + [Environment]::NewLine, [Text.Encoding]::ASCII)
foreach ($out in $name, "$name.sha256") {
    $target = Join-Path $dist $out
    if (Test-Path -LiteralPath $target) { [void](Get-PackagePath "dist/Coop/$out") }
    [IO.File]::Move((Join-Path $stage $out), $target, $true)
}
[IO.File]::Delete($source)
[IO.File]::Delete($readmePath)
[IO.Directory]::Delete($stage)
Write-Host "Verified $($files.Count) package files and $($included.Count) CDMP source files."
Write-Host "$hash  $name"
