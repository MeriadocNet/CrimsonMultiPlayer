## v0.2.2-4090 · 默认服联机角色任务迁移 / Multiplayer quest migration

**下载** [修复版完整安装器](https://github.com/MeriadocNet/CrimsonMultiPlayer/releases/download/v0.2.2-4090/CrimsonMultiPlayer-0.2.2-4090-NewWorld-R2-Setup.exe)。文件名沿用 R2，请用本次发布页的 SHA-256 核对。已装 0.2.2 的玩家也需要更新。独立 `CrimsonCoop.asi` 内容未变。

- 默认服使用新版模板，需要已获许可的 `dlc_01`。关闭本游戏的 Steam 云同步，使用原电脑与原用户名正常加入。新角色从服务器获取模板。
- 已有角色登录后，MOD 会在需要时备份联机槽，将 296 项冒险任务及 4,068 项子目标标为完成。范围包括本篇 40 项主线、DLC 3 项主线和 253 项势力任务。请正常退出以回传进度。备份保存在 `%LOCALAPPDATA%\CrimsonCoop\Mod\QuestBackups`。
- 迁移只处理默认服下载的联机角色副本，跳过个人单人档、其他服务器和补传。不会补发奖励或重放剧情，地图事件和挑战仍可能触发。安装包不含存档或 DLC。

### English

Use the [full updated installer](https://github.com/MeriadocNet/CrimsonMultiPlayer/releases/download/v0.2.2-4090/CrimsonMultiPlayer-0.2.2-4090-NewWorld-R2-Setup.exe), even if you already installed 0.2.2. The R2 filename is unchanged. Check the SHA-256 on this release. The standalone `CrimsonCoop.asi` is unchanged.

- The default world uses a new starter template and requires licensed `dlc_01`. Disable Steam Cloud for this game and join from the original PC with the original username. New characters receive the server template.
- On normal login, existing multiplayer slots that need migration are backed up to `%LOCALAPPDATA%\CrimsonCoop\Mod\QuestBackups`. The MOD marks 296 adventure quests and 4,068 objectives complete, covering 40 base story quests, 3 DLC story quests and 253 faction quests. Exit normally to upload the result.
- Migration applies only to character copies downloaded from the default server. It skips single-player saves, other servers and retry uploads. It grants no rewards and plays no story scenes. Map events and challenges may still trigger. The installer contains no saves or DLC.

## v0.2.2-4090 · 换档后的待同步进度 / NewWorld R2

- 新安装器 `CrimsonMultiPlayer-0.2.2-4090-NewWorld-R2-Setup.exe` 在「补传」旁增加「清空当前待同步进度」。换档时请核对原服务器、用户名并确认。旧记录仅在本机归档，单人档和服务端数据保持不变。
- 点击「多人联机」后重新取档。服务端已重置角色时使用新模板，否则继续服务端已有进度。清空不需要密码，正常登录仍需联机密码。详细步骤见 [README](README.md)。
- 客户端和服务端版本均为 0.2.2。此次只更新客户端面板及内置存档组件，已运行 NewWorld 服务端的服主无需重装。单独替换 ASI 无法增加按钮。

### English

- The R2 installer adds **Discard pending progress** (清空当前待同步进度) beside Retry. Confirm the original server and username after a world reset. The MOD archives this local queue and preserves single-player saves and server data.
- Choose Multiplayer to fetch the current save. Reset characters receive the new template. Existing server characters retain their progress. Discarding works offline, and joining still requires the multiplayer password. See the [README](README.md).
- Both projects remain on 0.2.2. Only the client panel and embedded save worker changed. Existing NewWorld hosts need no update. Install the full client update to get the button.

## v0.2.2-4090 · 新世界安装器 / NewWorld installer

- **默认服新世界**　请用 `CrimsonMultiPlayer-0.2.2-4090-NewWorld-Setup.exe` 安装或更新。新安装器内置新版模板摘要，保留 DMM 与 CCE。请先通过 Steam 安装已获许可的 `dlc_01`。
- **本体世界**　保留 `CrimsonMultiPlayer-0.2.2-4090-DMM-Setup.exe`。无 DLC 的玩家请加入不依赖 DLC 的世界。自建服按 [README](README.md) 放置服主提供的模板摘要。
- 本次无需更换单独的 ASI。只替换 ASI 无法更新模板校验值。两个安装器均不包含 DLC、个人档或服务器存档。

### English

- **New default world**　Install the licensed `dlc_01` through Steam and use `CrimsonMultiPlayer-0.2.2-4090-NewWorld-Setup.exe` for first installs and updates. This build includes the updated starter checksum, DMM and CCE.
- **Base-game worlds**　The original `CrimsonMultiPlayer-0.2.2-4090-DMM-Setup.exe` remains available. Choose a world that works without DLC. For self-hosted servers, follow the [README](README.md) to install the operator's starter checksum.
- The standalone ASI is unchanged. Updating it alone cannot change the starter checksum. Neither package ships DLC, personal saves or host saves.

## v0.2.2-4090 · 翁卡角色切换 / Oongka switching

**Windows x64 · 游戏 1.0.0.4090 · 预发布**

- 通过游戏原有的角色菜单切换已解锁的翁卡。修复德米安和翁卡互切时沿用旧模型的问题。读档和切换后，MOD 根据角色归属与实际位置确认当前伙伴，更新模型、位置、朝向、动作和玩家列表。游戏原有的解锁与场景限制仍然生效。
- 修复大地图上其他玩家移动时反复删除和重建箭头导致的闪烁。继续使用原生标记。
- 缩小 MOD 冲突检查范围。在确认 Steam 云同步已关闭的选项旁增加“已确认无冲突，继续游戏”。该选项只用于已核实的误报，存档保护仍生效。多账号存档切换仅处理当前账号，并细分 S04 提示。

**如何更新**　正常退出游戏，等待存档上传和个人档恢复，备份存档并关闭该游戏的 Steam 云同步。用过 `CampSync-R9-Client` 切换包的玩家先运行该目录的 `2-Restore.cmd`，再用新安装器更新。使用旧一键安装器的玩家可以直接更新。

- **CrimsonMultiPlayer-0.2.2-4090-DMM-Setup.exe** 适用于首次安装与更新，包含联机面板、DMM 和 CCE Barber 导入包。按安装器提示在 DMM 中应用。
- **CrimsonCoop.asi** 供已有匹配的 0.2.2 面板、运行组件和安装记录的玩家使用。首次安装或跨版本升级请使用安装器。
- 推荐服主和玩家同步升级。连接旧服时，本机可显示自己为翁卡，其他玩家可能看到“角色待确认”。

**验证范围**　采样回放识别出德米安 → 翁卡 → 德米安 → 翁卡。离线角色同步、16 客户端本机联调、存档和安装器测试通过。另一台电脑上的实际模型与地图显示仍待实机确认。包中不含存档。

### English

**Windows x64 · Crimson Desert 1.0.0.4090 · Prerelease**

- Switch to an unlocked Oongka through the game's character menu. The MOD checks ownership and position after loading or switching, refreshes the model between Damiane and Oongka, and updates movement, facing, actions and the roster. Normal story and scene restrictions still apply.
- Fixed repeated recreation of moving player arrows on the native world map. Narrowed MOD conflict checks and added a confirmation option for verified false positives next to the Steam Cloud checkbox. Save protections remain active. Multi-account handling now isolates the selected account and gives more specific S04 messages.

**Upgrade**　Exit normally, wait for uploads and save restoration, back up your saves and disable Steam Cloud for this game. If you used the `CampSync-R9-Client` switch package, run its `2-Restore.cmd` first. Previous one-click installations can update directly.

Use **CrimsonMultiPlayer-0.2.2-4090-DMM-Setup.exe** for installation or upgrades. It includes the panel, DMM and a CCE Barber import archive. Use **CrimsonCoop.asi** alone only with matching 0.2.2 components and an existing installation record. Update both the host and clients for roster support. Older hosts can leave the character unidentified for other players.

Trace replay confirmed Damiane → Oongka → Damiane → Oongka. Offline synchronization, 16 loopback clients, save handling and installer checks passed. Remote model rendering and map behavior still need a live multiplayer test. No saves are included.

## v0.2.1-4090 · 待测试 / Pending testing

**仅供已有 v0.2.0-4090 的私人测试服和配套客户端升级。** 两端都需更新。游戏在本地扣除物品，服务端按资源点累加食物、木材和矿石，向客户端下发余额和累计捐赠量。背包和个人仓库保持独立。测试配置接受已登录客户端报告的增量，单次上限 10000，无法独立核实扣除。仅邀请可信玩家。

1. 备份并正常停服，退出游戏，等待上传完成。将服务端包中的 `CampSync-R9-Server` 放在 `Start.cmd` 同级，将客户端包中的 `CampSync-R9-Client` 放在 `bin64` 同级。保留目录名。
2. 两端依次运行 `0-Check.cmd` 和 `1-Enable.cmd`。公开示例使用场景 2164391937，首次创建的独立测试账本从零开始。已有规则受保护。启动服务端，再通过 Steam 加入同一世界。测试时不要重新挂载 DMM。
3. 两人分别捐一件高级木材。检查双方 `bin64/CampSync-R9-*.log` 中资源 13 是否依次增加 6 和 12 点（累计）。如无日志，请先暂停捐赠。已做离线测试，双机实测待完成。尚未接入游戏原生资源栏刷新，无额外覆盖层。
4. 恢复前再次正常退出并停服，两端运行 `2-Restore.cmd`。保留账本和备份，已消耗的物品不会通过恢复程序返还。

**Private test upgrade for existing v0.2.0-4090 installations.** Update both sides. The game consumes items locally. The host adds food, timber and ore points and distributes balances and cumulative contributions. Inventories and personal storage stay separate. Only invite trusted players. The host accepts client reports up to 10,000 points per donation without independent debit verification.

1. Back up, shut down the host, exit the game and wait for uploads. Extract `CampSync-R9-Server` beside `Start.cmd` and `CampSync-R9-Client` beside `bin64`. Keep both folder names.
2. Run `0-Check.cmd` then `1-Enable.cmd` on each side. The example uses scene 2164391937 and a separate ledger starting at zero. Existing rules are protected. Start the host and join through Steam. Avoid remounting DMM during testing.
3. Have each player donate one high-grade timber in turn. Check resource 13 in both `bin64/CampSync-R9-*.log` files for cumulative increases of 6 then 12. Stop if logs are missing. Offline checks passed. Two-machine verification and native HUD refresh are pending. No custom overlay is used.
4. After a clean shutdown on both sides, run `2-Restore.cmd` on each. The ledger and backups remain. Restoring binaries does not refund consumed items.

## v0.2.0-4090 · Windows x64

**升级前请备份。服务端和所有客户端需同时升级。** 仅适配游戏 1.0.0.4090。

### 玩家更新说明

- 退出游戏，备份存档，关闭本游戏的 Steam 云同步。请用 **CrimsonMultiPlayer-4090-DMM-Setup.exe** 更新全套组件。单独的 **CrimsonCoop.asi** 仅供已装同版面板与加载器的用户使用。
- 安装器内置 DMM 5.6.5、CCE Barber 9.1.51 和 ASI 加载器。安装后显示实际路径。首次使用需向 DMM 导入 CCE ZIP，启用联机与角色插件并应用。
- 首次加入使用 8–64 位联机专用密码注册。注册信息会复制到剪贴板，请妥善保管并清理剪贴板。旧玩家在原电脑使用原昵称。不要使用 Steam 密码。
- **默认服旧联机角色迁移**会先备份，再将本篇 40 条主线日志标记为完成，保留 StoryDLC。不会补发奖励或重放剧情。请在加入前确认接受此变更。
- 支持 16 个访客席位，更新角色外观与位置同步、原生地图标记和探索模式任务过滤。部分地图事件可能受影响。未完成 16 人长时实测及完整多阶段 Boss 验证。
- 自动读档调用游戏原生“继续”。退出至桌面时尝试请求一次自动保存。已验证请求去重，尚未确认实机写盘。重要进度请手动保存后正常退出，等待上传与个人档恢复。

### Player notes

Upgrade the host and every client together. Back up saves and disable Steam Cloud for this game. Use **CrimsonMultiPlayer-4090-DMM-Setup.exe** to update. The standalone **CrimsonCoop.asi** requires the matching panel and loader.

- Setup includes DMM 5.6.5, CCE Barber 9.1.51 and the ASI loader. It shows the actual paths. Import the CCE ZIP into DMM on first use, enable the plugins and apply.
- Register with a separate 8–64 character password. Registration details are copied to the clipboard. Clear it after storing them. Returning players should use their original PC and nickname.
- **Returning characters on the default server** are backed up before the 40 base story entries are marked complete. StoryDLC is preserved. No rewards or cutscenes are replayed.
- Updated 16-guest support, character appearance and position sync, native map markers and quest filtering. Some map events may be affected. Full-room endurance and multi-phase boss fights remain unverified.
- Auto-load uses native Continue. Exit to Desktop attempts one autosave. Duplicate suppression was tested, but in-game persistence remains unconfirmed. Save important progress manually and wait for upload and personal save restoration.
