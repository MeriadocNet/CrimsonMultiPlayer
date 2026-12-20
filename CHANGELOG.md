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
