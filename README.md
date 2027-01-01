# 单人操控多名角色 (One Person, Many Characters)

单人操控 2–6 名角色的《杀戮尖塔 2》模组。在回环地址建立本地大厅，开局后通过单机服务复用原版多人流程，**不新增自绘界面**
（唯一例外是一颗复制原版按钮样式的「切换队员」按钮）。

Play a 2–6 character party by yourself in *Slay the Spire 2*. The whole run reuses the vanilla
multiplayer flow with local fake clients — no custom-drawn UI.

- 游戏版本：**0.115.0**（sts2 0.1.0.0 / .NET 9 / Godot 4.5.1）
- 模组版本 1.0.5
- 模组 id：`OnePersonManyCharacters`
- 作者：[@Coll-ed](https://github.com/Coll-ed)
- 许可：MIT（见 `LICENSE`）

---

## 它做什么

| 能力 | 说明 |
|---|---|
| 组队 | 主菜单「单人操控多名角色」→ 原版多人房（ENet 本地房，不走 Steam）→ 选人界面加人/踢人/指派职业 |
| 各自独立 | 牌组、能量、星辉、遗物、药水、金币、血量都是按人的 |
| 换人 | `F1`–`F6` 直切第 1–6 位，`Tab` 循环，或点头像 / 右下角按钮（随时可切，必要时会撤销他的"结束回合"） |
| 回合 | 每个队员各点一次「结束回合」，全员结束后敌人才动（与原版联机一致） |
| 奖励 / 事件 / 商店 / 火堆 / 宝箱 | 按人独立结算，做完交给下一位；共享事件走原版投票 |
| 地图 | 当前操控者的票复刻给全队，不等票 |
| 升幕 | 没按过「继续」的人接手，没待确认内容/已阵亡的代确认 |
| 恐惧模式（Dread） | 选人界面同样可加人、指派职业、切换编辑对象（**2026-11-30 实机验证通过**） |

## 安装

1. **安装并启用 BaseLib**。当前使用 3.4.10 验证。
2. 把 `OnePersonManyCharacters.dll` / `.pck` / `.json`（以及 `.pdb`，可选）放进
   `Slay the Spire 2/mods/OnePersonManyCharacters/`。
3. 启动游戏，主菜单会出现「单人操控多名角色」。
   `config.ini` / `settings.json` 和 BaseLib 配置文件在更新时请保留。

> 不要和本模组的旧版本（`LocalParty` 这个 id）同时装：两个都带「单人组队」时，控制权会互相抢。

## 配置

### `mods/OnePersonManyCharacters/settings.json` —— 诊断开关（**默认不打日志**）

```json
{
  "log": false,
  "_说明": "log = 是否输出本模组的诊断日志。默认 false（只输出 Error，正常游玩不刷屏）。排查问题时改成 true，重启游戏生效。"
}
```

- `log = false`（默认）：本模组**不往游戏日志里写 Info/Warn**，只保留 `Error`（真故障，方便反馈）。
  正常游玩时日志里看不到本模组的行，不会把别人的日志/玩家数据刷满。
- `log = true`：输出全部诊断日志（组队、换人、奖励交接、补丁自检……），排查问题时用。
- 文件不存在时启动会自动生成一份默认的（就上面这段）。

### `mods/OnePersonManyCharacters/config.ini` —— 旧配置迁移

在 BaseLib 的模组设置页调整玩法参数。

```ini
[party]
size = 3                      ; 队伍人数 2–6
characters =                  ; 留空 = 除队长外随机补齐；也可写角色 Id，逗号分隔
[controls]
auto_switch_after_end_turn = true   ; 某人结束回合后自动交给下一位还能动的人
```

## 构建

```powershell
pwsh -File build.ps1 -Clean      # dotnet build → dist\OnePersonManyCharacters\
pwsh -File install.ps1 -Apply    # 拷进游戏 mods 目录
```

引用全部来自 `..\_refs\`（sts2.dll / 0Harmony.dll / BaseLib.dll），不触碰游戏安装目录。
`tools\MakePck` 用来程序化生成 `.pck`（本地化 + 图标），`tools\verify-changes.ps1`
对编出来的 dll 做结构断言，`tools\selfcheck.ps1` 做端到端自检（含对 `vendor\` 里一份旧构建样本的反向对照，
该目录只用于本地校验，不进发布包）。

## 已知限制

- 火堆切人会刷新当前角色可用的选项，已选完和阵亡的角色会跳过。疾速宝箱沿用原版规则，五人显示 10 件、六人显示 12 件，分两轮领取，不额外发金币。
- 大厅/选人界面的卡顿有一部分来自其他模组各自的钩子。
- 恐惧模式：只覆盖了选人界面（加人/指派/切换编辑对象已实机验证）；Dread 专属的"轮换角色"卡片行为未做特殊处理。
- 诊断日志默认关闭，见上面 `settings.json`；`log=true` 后才会写 Info/Warn，`Error` 始终输出。

## 许可

MIT，见 `LICENSE`。`vendor\` 目录只是本地校验用的旧构建样本，不随发布包分发。
