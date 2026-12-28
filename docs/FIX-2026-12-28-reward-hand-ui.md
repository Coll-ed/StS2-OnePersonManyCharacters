# 2026-12-28 · 奖励跳过问题核对 + 隐藏旁边队友手牌开关

## 1. 奖励不选完无法跳过

核对源码与 git 历史：该反馈对应的修复已经在 `31a9866`（2026-12-02 19:33）落入当前源码，并存在于本次部署前已安装的 DLL 中：

- `PartyRewardsFlow.ConfirmedSets`：按玩家按过「继续」记账，不再拿 `AllRewardsSuccessfullySelected` 判断；跳卡不会永久被当成未确认。
- `TryAdvanceToNextMember` 逐一切换未确认成员；全员确认后 `CloseSets` 按原版 `SkipRewardsSetOnStackTopForPlayer` 语义结算残留 set。
- `PartyRewardsRoomExitPatch` 在退房时清掉其他成员残留奖励栈，避免下一房间弹旧奖励。
- `LocalPartyRewardsProceedPatch` / `PartyRewardsRoomExitPatch` 都已编进当前 DLL；`tools/verify-changes.ps1` 中对应奖励断言通过。

因此本轮**没有再改奖励逻辑**，只重新编译并部署当前修复版。未重新实机跑完整“多人多角色、部分跳过奖励”的对局；如仍能复现，需要按当前版本重新抓 `[OnePersonManyCharacters]` 奖励日志定位。

## 2. 隐藏队友手牌（新修）

反馈：旁边浮现的队友手牌会挡住画面，且没有关闭方式。

- `src/Core/PartyConfig.cs`：新增 `HideTeammateHands`，默认 `true`；读取 `config.ini` 的 `[ui] hide_teammate_hands`（bool）。
- `src/Ui/PartyHandProjection.cs`：`Sync(runState)` 最前面检查配置；隐藏时调用现有 `HideAll()` 并直接返回，不再创建/刷新小牌投影；若之前已生成也保持隐藏。
- `mod/config.ini` 与安装目录 `mods/OnePersonManyCharacters/config.ini` 都加入：
  ```ini
  [ui]
  hide_teammate_hands = true
  ```
  想恢复显示改为 `false`，重启游戏生效。默认不写配置文件时也为隐藏（true）。

## 验证与部署

- `dotnet build LocalPartyPlus.csproj -c Release`：成功，0错误；1个原有 nullable 警告（`SequentialRestSiteChoicePatch.cs:30`）。
- 已部署新 DLL/PDB，SHA-256 `D56BA5D5…F2F8CFE5`；备份在 `D:/AI/SpireKit/backups/mod-fix-20261228/`。
- 重启游戏后日志显示 `OnePersonManyCharacters` 正常加载，延迟安装补丁成功 self-check patched 48 methods，Solo Party 按钮已加入，无新错误。
- `tools/verify-changes.ps1`（PowerShell 7）自身通过除一个与本改动无关的既有断言外全部通过：`FAIL 放弃时走阵亡演出（ShowGameOverScreen） 没有用 hasResult 区分有无结果`；基线的奖励/切换/投影相关断言均 PASS。未修改该旧逻辑。
- 未在实际多人战斗截图中视觉复核隐藏效果；默认 true 在加载时即生效，若要恢复，改配置 false。
