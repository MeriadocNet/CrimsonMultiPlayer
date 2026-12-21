# CrimsonMultiPlayer

[中文](#中文) · [English](#english) · [Download / 下载](https://github.com/MeriadocNet/CrimsonMultiPlayer/releases) · [CrimsonDedicatedServer](https://github.com/MeriadocNet/CrimsonDedicatedServer)

**[v0.2.2-4090 预发布 / Prerelease · 更新与迁移说明 / Release and migration notes](CHANGELOG.md)**

## 中文

《红色沙漠》Windows x64 **1.0.0.4090** 非官方实验性联机 MOD。请从 Steam 启动正版游戏。玩家无需安装 Python 或 PowerShell 7。游戏内可切换已解锁的翁卡。

### 根据世界选择安装器

**默认服 `crimson.meriadoc.net:31337` 的新世界需要 `dlc_01`。** 加入前先确认服主使用的世界存档和新角色模板。世界决定所需的游戏资源，安装器决定 MOD 如何校验初始存档。所有安装包均不含 DLC 或存档。

#### 有 DLC，加入默认服新世界

1. 用有许可的账号在 Steam 安装并启用 `dlc_01`，确认游戏版本仍是 4090。
2. 下载 [CrimsonMultiPlayer-0.2.2-4090-NewWorld-R2-Setup.exe][newworld]。文件名沿用 R2。请核对发布页的 SHA-256，已装旧版 0.2.2 的玩家也请用本次修复版更新。
3. 按下方步骤安装，从 Steam 启动，在「选择游戏模式」中保留默认地址，点击「多人联机」。

#### 无 DLC，加入本体世界

1. 选择本体服务器，向服主确认世界存档和新角色模板都不依赖 DLC。
2. 自建服推荐[新版 R2 安装器][newworld]，可清空本机旧进度。按下方步骤安装服主提供的模板摘要文件。需要旧版内置摘要时才使用[原版 DMM 安装器][original]，该版本没有清空按钮。
3. 从 Steam 启动，在「选择游戏模式」中将默认地址改为服主提供的 `域名:端口` 或 `IP:端口`，点击「多人联机」。

有 DLC 的玩家也可以加入本体世界。自建服若要求 DLC，请先安装相应内容。只要正确放置该服的模板摘要，两个安装器都可用于自建服。服主请看[服务端启动说明][host]。

### 安装与加入

1. 备份存档并关闭本游戏的 Steam 云同步。用当前账号在单人模式至少保存一次，再正常退出。使用过 R9 切换包的玩家请先按[迁移说明](CHANGELOG.md)恢复。
2. 运行上面选定的安装器。它能自动识别 Steam 目录，支持安装、更新和卸载。首次安装请在 DMM 中导入附带的 CCE 压缩包，启用并应用。若已有其他加载器，按兼容性提示操作，勿直接覆盖 `winmm.dll`。
3. **仅自建服**需要向可信服主索取模板摘要文件。保留原文件名，放入 `%LOCALAPPDATA%\CrimsonCoop\TrustedStarters`，若目录不存在请新建。文件名为服务器证书的 SHA-256 加 `.sha256`，内容是模板的 SHA-256。请勿误用安装器的校验文件。默认服只使用内置摘要。
4. 从 Steam 启动，填写服务器地址、用户名和联机专用密码，勾选「已确认关闭 Steam 云同步」，点击「多人联机」。老玩家请用原电脑和原昵称。服务器没有该角色时会下发模板，有角色时会加载独立联机进度。默认服会先备份需要迁移的联机档，再将 296 项冒险任务和 4,068 项子目标标为完成，含 DLC。正常退出后回传。备份在 `%LOCALAPPDATA%\CrimsonCoop\Mod\QuestBackups`。仅更新联机任务记录，保留个人单人档。若出现个人档覆盖提示，请取消并退出。
5. 主菜单按 **F8** 切换面板。正常退出，等待进度上传和单人档恢复完成，勿强制结束辅助进程。若提示补传，请先处理待上传进度。

### 服务器换档后仍提示待回传

世界未更换且想保留上次的进度时，请用原用户名点「补传」。**服主已换档并重置角色时，请勿补传旧档。**

1. 使用 [0.2.2 NewWorld R2 安装器][newworld]更新。启动游戏，在「选择游戏模式」中选原服务器，填入原用户名。
2. 点「补传」旁的「清空当前待同步进度」，核对服务器与用户名后确认。它只归档本机这名角色的待回传记录，无需密码。个人单人档、其他角色和服务器数据均保留。游戏正使用该角色或单人档尚未恢复时无法清空。
3. 提示已备份后，输入联机密码，确认 Steam 云同步已关闭，点「多人联机」。服务器已重置角色时会下发新模板。若仍有该角色的存档，服务器会返回已有进度。

归档记录位于 `%LOCALAPPDATA%\CrimsonCoop\Players\<角色目录>\Discarded` 下按时间命名的子目录。原联机槽保留在本机独立目录。请勿把归档复制到单人存档目录。

**常见问题**　提示「初始存档缺失或校验失败」时，先核对安装包或自建服摘要。单独更换 `CrimsonCoop.asi` 无法更新模板校验值，它仅适用于已有匹配面板、ASI 加载器和安装记录的玩家。S02 表示无法匹配当前 Steam 账号，请勿删除其他账号目录。若显示「场景不同」，请让服主确认模板已离开开篇场景 `2164391936`。

### 实现范围

启动时选择单人或多人、收藏服务器及备注、右侧半透明玩家和延迟列表、角色状态和位置同步、独立角色进度、退出恢复单人档、多账号匹配。主机支持最多 16 个访客席位。任务、NPC 与物理状态可能存在差异，未验证 16 人同时在线的长期稳定性。发行包不含存档。

### 编译环境

Windows x64、VS 2022 桌面 C++、Windows SDK、Git、CMake 3.24+、.NET 10 SDK、PowerShell 7.3+、Python 3.14。下方为原生插件编译命令，完整打包依赖见 [BUILD.md](BUILD.md)。

## English

Unofficial experimental multiplayer MOD for **Crimson Desert 1.0.0.4090**, Windows x64. Start your licensed copy through Steam. Players do not need Python or PowerShell 7. You can switch to an unlocked Oongka in the game.

### Launching with or without DLC

**The new world at `crimson.meriadoc.net:31337` requires `dlc_01`.** Check which world and starter template the host uses. The world determines which game resources you need. The installer sets the expected checksum for the default server's starter save. No installer contains DLC or saves.

#### With DLC · Join the new default world

1. Install and enable `dlc_01` through Steam using an account that owns it. Check that the game is still on build 4090.
2. Download [CrimsonMultiPlayer-0.2.2-4090-NewWorld-R2-Setup.exe][newworld]. The R2 filename is unchanged. Verify the SHA-256 on the release page. Install this fix even if you already have 0.2.2.
3. Follow the installation steps below. Launch from Steam, keep the default address in the mode selector and choose **Multiplayer** (`多人联机`).

#### Without DLC · Join a base-game world

1. Ask the host to confirm both the world save and the starter template work with the base game alone. The current default world requires DLC.
2. For a self-hosted world use the [R2 installer][newworld] and install the operator’s template checksum as described below. The [original DMM installer][original] retains the original built-in checksum and lacks the discard button.
3. Launch from Steam. In the mode selector, replace the default address with the host's `hostname:port` or `IP:port`, then choose **Multiplayer**.

Players who own the DLC can also join base-game worlds. If a self-hosted world requires DLC, install the corresponding content. Either installer works for self-hosted servers once you supply that host's template checksum. See the [server startup guide][host] to host your own world.

### Install and join

1. Back up your saves, disable Steam Cloud for this game, save at least once in single player with the current account and exit normally. If you used the R9 switch package, follow the [restore instructions](CHANGELOG.md) first.
2. Run the installer selected above. It detects Steam libraries and supports install, update and uninstall. On first use, import the bundled CCE archive into DMM, enable it and apply the changes. Follow loader compatibility prompts. Avoid overwriting `winmm.dll` manually.
3. **Self-hosted servers only.** Obtain the public template checksum file from a trusted operator. Place it unchanged in `%LOCALAPPDATA%\CrimsonCoop\TrustedStarters`, creating the folder if needed. Its name is the SHA-256 of the server certificate plus `.sha256`. Its contents are the template SHA-256. The installer's checksum file serves a different purpose. The default server uses only the built-in checksum.
4. Launch through Steam. Enter the address, username and dedicated multiplayer password. Confirm Steam Cloud is off and click **Multiplayer**. Returning players should use their original device and nickname. The host sends the starter template for new characters and restores separate progress for existing ones. For existing characters on the default server, the MOD backs up multiplayer slots that need migration to `%LOCALAPPDATA%\CrimsonCoop\Mod\QuestBackups` and marks 296 adventure quests and 4,068 objectives complete, including DLC. Exit normally to upload. Personal single-player saves are excluded. Cancel any unexpected personal save overwrite prompt and exit.
5. Press **F8** at the main menu to toggle the panel. Exit normally and let the helper upload progress and restore personal saves. Resolve pending uploads before retrying.

### Pending upload after a world reset

If the world is unchanged and you want to keep your last session, use **Retry** (补传). **When the host has replaced the world and reset characters, avoid uploading the old save.**

1. Update with the [0.2.2 NewWorld R2 installer][newworld]. In the startup mode selector, select the original server and enter the original username.
2. Click **清空当前待同步进度** (Discard pending progress) next to Retry. Verify the server and username before confirming. This local action needs no password. It archives only this character’s pending transfer, leaving personal saves, other characters and server data intact. It is blocked while the character is busy or personal saves await restoration.
3. Enter the multiplayer password, confirm Steam Cloud is off and click **Multiplayer**. The server supplies the new template if it has reset your character. Otherwise, it returns your existing progress.

Queue files are archived in a timestamped folder under `%LOCALAPPDATA%\CrimsonCoop\Players\<identity>\Discarded`. The old multiplayer slots stay in their isolated profile. Keep these files out of your personal save directory.

**Troubleshooting**  If the starter save is missing or fails verification, check the installer or the self-hosted server's template checksum. Replacing `CrimsonCoop.asi` alone cannot update the expected checksum. The standalone plugin requires a matching panel, ASI loader and installation record. S02 means the current Steam account could not be matched. Keep all other account directories. If scenes differ, ask the host to check that the template is past opening scene `2164391936`.

### Features and limits

Mode selection, saved servers and notes, translucent right-side player list with latency, position and state synchronization, separate character progress, personal save restoration and multi-account selection. Hosts accept up to 16 guests. Quest, NPC and physics differences can occur. Sustained 16-player operation remains unverified. Releases contain no saves.

### Build

Windows x64, VS 2022 Desktop C++, Windows SDK, Git, CMake 3.24+, .NET 10 SDK, PowerShell 7.3+ and Python 3.14. Native build from the repository root is shown below. See [BUILD.md](BUILD.md) for packaging inputs.

~~~powershell
cmake -S coop/Native -B .work/coop-build -G "Visual Studio 17 2022" -A x64
cmake --build .work/coop-build --config Release
ctest --test-dir .work/coop-build -C Release --output-on-failure
~~~

### 许可与致谢 / License and credits

项目代码使用 GPL-3.0-only，第三方组件保留原许可。游戏及相关资产权利归原权利人所有。本项目与游戏开发商和发行商无隶属关系。

Project code is GPL-3.0-only. Third-party materials retain their own terms. Game rights remain with their respective owners. Unofficial and unaffiliated.

[CDMP upstream](https://github.com/itschaoticdev/cdmp/tree/2371474f65b2571739c75b9e3cb29c81d6bd273e) · [Original co-op project](https://github.com/blizz3010/CrimsonDesertCoop) · [Credits](coop/GameKit/CREDITS.md) · [Third-party notices](coop/GameKit/THIRD-PARTY-NOTICES.txt) · [LICENSE](LICENSE)

[newworld]: https://github.com/MeriadocNet/CrimsonMultiPlayer/releases/download/v0.2.2-4090/CrimsonMultiPlayer-0.2.2-4090-NewWorld-R2-Setup.exe
[original]: https://github.com/MeriadocNet/CrimsonMultiPlayer/releases/download/v0.2.2-4090/CrimsonMultiPlayer-0.2.2-4090-DMM-Setup.exe
[host]: https://github.com/MeriadocNet/CrimsonDedicatedServer#readme
