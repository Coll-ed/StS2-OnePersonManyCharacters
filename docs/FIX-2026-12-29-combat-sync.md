# 2026-12-29 修复：单人操控多名角色进不了战斗（v1.0.4）

## 现象与实机证据

用户在本地小队开局后走到第一场战斗时无法进入战斗。旧日志（13:13 左右）关键序列：

```text
Embarking on a multiplayer Dread run. Players: Player 1, IRONCLAD, Player 2, SILENT.
[OnePersonManyCharacters] Local ENet host has no connected peers in-run — reporting NetGameType.Singleplayer ...
[CombatStateSynchronizer] Broadcasting combat sync message to all peers
[ERROR] System.InvalidOperationException: Tried to combat sync without a valid run lobby!
    at AiTeammate.AiTeammateCode.Patches.CombatStateSynchronizerPatch.BeforeCheckSyncCompleted(...)
...
[ERROR] GameAction MoveToMapCoordAction ... completed with exception ... Tried to combat sync without a valid run lobby!
```

同时 `RunState` 是原版多人 Host 路径创建，而 `PowerCmd` 无关；问题在 LocalParty 的网络类型伪装时机。

## 根因

`LocalPartyFakeSingleplayerPatch` 原本在 `NetHostGameService.get_Type` 里，只要“本地房标记 + 局内 + 无真实 peer”就返回 `NetGameType.Singleplayer`。

但 `RunManager.SetUpNewMultiplayer` → `InitializeRunLobby` 在 `State` 已设置、`RunLobby` 尚未创建时就会读一次 `netService.Type`：

```csharp
if (netService.Type.IsMultiplayer())
    RunLobby = new RunLobby(...);
CombatStateSynchronizer = new CombatStateSynchronizer(NetService, RunLobby, state);
```

伪装过早生效 → 误判为单人 → `RunManager.RunLobby` 永远是 `null`，`CombatStateSynchronizer._runLobby` 也是 null。之后进入地图触发 `StartSync` 时若类型读回 Host（本地房 UI 状态已被清理/变化），原版与 PlainLink/AiTeammate 的前缀会走入多人战斗同步并要求 `_runLobby != null`，直接抛出上面的异常，首场战斗卡死。

另有循环依赖：假单机是否生效影响 `PartyController.Active`，而旧修复尝试用 `Active` 当守卫会自我锁死。

## 修复（全部在 OnePersonManyCharacters 本体）

1. **修复伪装时机（核心）**：`LocalPartyRoom` 新增独立于大厅 UI 的会话身份 `OwnedLobby` / `IsLocalHostSession`；`BeginHostSession()` 在创建本地 ENet 房时开启，`Bind(lobby)` 记录房对象；`Reset()`（大厅 UI 清理）只清当前大厅引用，不再丢掉“这局来自本地小队”的身份；对局清理 `RunManager.CleanUp` 调 `EndSession()` 结束会话。
2. **假单机兜底守卫**：`LocalPartyFakeSingleplayerPatch` 改为只认持久会话标记，并要求 `RunManager.Instance.RunLobby != null` 后才允许把 `NetHostGameService.Type` 报成 `Singleplayer`。这样 `InitializeRunLobby` 首次读取仍是 Host，正常创建 `RunLobby` 与 `CombatStateSynchronizer`；初始化完成后才进入单机同步分支。去掉对 `PartyController.Active` 的循环依赖。仍要求 `Platform == None`、局内、`ConnectedPeers.Count == 0`，不碰真联机。
3. **开局分流身份判断**：`LocalPartyStartRunPatch` 用 `ReferenceEquals(lobby, LocalPartyRoom.OwnedLobby)` 识别自己的本地小队房，不再依赖会被大厅清理提前置空的 `IsActive`；命中时仍走 `StartNewSingleplayerRun` + 单机扩人流程。
4. **自检**：`ModEntry.LogPatchSelfCheck` 增加汇报 `NGame.StartNewMultiplayerRun` 是否由本模组成功打补丁。
5. 版本 `1.0.3 → 1.0.4`，同步清单与工坊说明。

## 验证

- `dotnet build LocalPartyPlus.csproj -c Release --no-restore`：**0 错误**，仅既有 `SequentialRestSiteChoicePatch.cs` 可空拆箱 warning。
- 真实新进程（13:24 启动，加载修复版）从主菜单 →「单人操控多名角色」→ 恐惧模式 → 邀请本地第二名角色（共三名角色）→ 全员准备，实机复现路径。
- 修复版新日志（13:25）：

```text
[OnePersonManyCharacters] Local party lobby started on ENet port 33771 (max 4).
[OnePersonManyCharacters] Bound local party lobby (players=2, max=11, editTarget=1).
Embarking on a multiplayer Dread run. Players: Player 1, IRONCLAD,Player 2712313857, SILENT,Player 2712313858, IRONCLAD. Seed: NUJAAP2H87YC
[OnePersonManyCharacters] Local ENet host is initialized in-run with a valid RunLobby — reporting NetGameType.Singleplayer so combat/reward sync does not wait for the fake local members.
[OnePersonManyCharacters] Auto-advance hooked: rest=True, events=True, treasure=True.
[CombatStateSynchronizer] Broadcasting combat sync message to all peers
[CombatStateSynchronizer] Waiting to receive all sync messages from all clients
[OnePersonManyCharacters] Switching to member 2712313857 (from Prefix, slot 2).
[OnePersonManyCharacters] Event: showing Neow for member 2712313857.
...
[CombatStateSynchronizer] Broadcasting combat sync message to all peers
[CombatStateSynchronizer] Waiting to receive all sync messages from all clients
[INFO] Creating NCombatRoom with mode=ActiveCombat encounter=THINGS_HANGING_WORMS_WEAK.
[OnePersonManyCharacters] Switching to member 1 (from OnTurnStarted, slot 1).
```

- 实机截图确认三人队伍进入第一场战斗、第 1 回合可操作。该新进程日志中 `Tried to combat sync without a valid run lobby` / `MoveToMapCoordAction ... exception` 匹配数 = **0**。
- 同时验证了自动恢复的旧存档可正常进入战斗并切换队员；测试用的临时两角色存档由助手在游戏内放弃，随后新建三角色 Dread 本地小队完成上述验证。
- 最终发布 DLL（仅移除了诊断日志、行为与验证版一致）SHA256 `2D6230A9AE3F0A60853CDAD7FCBC2141C5D8DC996DF351D50488F51CC369FE5E`，146,432 字节；已部署到 `mods/OnePersonManyCharacters`，运行中的测试进程未重启。
- 回滚：还原 `src/Patches/Mp/LocalPartyRoom.cs`、`LocalPartyFakeSingleplayerPatch.cs`、`LocalPartyVanillaHostPatch.cs`、`src/Core/ModEntry.cs`、`src/Patches/Combat/ResetLocalPartyAfterRunPatch.cs` 及版本号/工坊 changeNote 后重建上传。
