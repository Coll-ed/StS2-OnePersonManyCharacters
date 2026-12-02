# LocalPartyPlus —— 「单人控制多角色」的源码级工程（sts2 0.114）

## 做了什么

工坊模组 **单人控制多角色 / LocalParty v0.7.6**（工坊 id `3770627684`，MIT 许可）作者只发布 DLL，
最后一次跟版是 `v0.107.1–v0.109.0`；游戏现在是 **v0.114.0**，DLL 里有 7 处对 `sts2.dll` 的引用已经解析不到。

这一轮不再打 IL 补丁（上一轮的 `out\LocalParty.patched.dll` 只补好了 5/7），改成：

1. 用 `ilspycmd` 把 `LocalParty.dll` **反编译成 37 个 C# 文件**（`_decompile\LocalParty\` 留原始输出）；
2. 重组为 **源码级工程**（`src\`，按 Core / Party / Patches / Ui / Compat 分层），
   用 `Godot.NET.Sdk 4.5.1` + `net9.0` 对着 0.114 的 `sts2.dll` 重新编译；
3. 编译期暴露出来的每一处 API 漂移，**按 0.114 的真实签名在源码里改掉**（见 `docs\COMPAT-0.114.md`）；
4. 产出一个可直接放进 `mods\LocalParty\` 的完整模组目录（`build.ps1` 组装、`install.ps1` 安装）。

现在游戏再更新，只需要改源码重编，不再需要 Cecil/IL 那套。

## 为什么这么选（含否掉的方案）

| 方案 | 结论 | 原因 |
|---|---|---|
| 继续 IL 打补丁（上一轮做法） | 否 | 越补越脆：`OnPicked` 多参数、`StartNewSingleplayerRun` 首参换类型这两种**要重排参数/造对象**的漂移，改 IL 等于手写汇编，且每次游戏更新都要重打 |
| 重写一个自己的 mod（早先讨论过） | 否（暂时） | 37 个文件 ~5000 行，hand-rolled 多角色热座逻辑（战斗 UI 重绑、Hook 选择串行、宝箱/奖励轮转、商人库存重绑）重写成本极高且没有实机验证条件 |
| **反编译 → 源码工程 → 对着新 API 编译** | 采用 | 编译器会把"签名变了"一次性全爆出来（这次爆了 94 条），改的是 C# 而不是字节码；MIT 许可允许这样分发，保留 LICENSE 与上游署名 |

反编译产物里那些"不是人写的"东西也顺手修了（否则编不过或语义错），逐条记在 `docs\COMPAT-0.114.md` 的「编译器/反编译器产物」一节。

## 怎么验证的

**没有启动游戏**（用户明确要求：模组多、启动很慢）。全部是静态证据：

```powershell
# 1) 编译：0 errors
pwsh -File .\build.ps1
#    → 已成功生成。0 个警告 / 0 个错误；dist\LocalParty\LocalParty.dll SHA256=1B2E5F19…

# 2) 断链扫描：我们的 dll vs 0.114
powershell ...\还不够难\tools\CompatScan\bin\Debug\net9.0\CompatScan.exe `
    .\dist\LocalParty.dll "..\_refs\game\sts2.dll"
#    → mod=LocalParty.dll  scannedGameRefs=494  missing=0   (exit 0)

#    对照：工坊原版同一命令 → exit 2，5 个成员解析不到
#    ActChangeSynchronizer::OnPlayerReady(Player)
#    MerchantInventory::get_AllEntries()
#    RunManager::OnEnded(Boolean) -> SerializableRun
#    NGame::StartNewSingleplayerRun(CharacterModel,…)
#    TreasureRoomRelicSynchronizer::OnPicked(Player,Nullable`1)

# 3) 字符串命名的 Harmony/反射目标（编译器管不到的那一半）
pwsh -File .\tools\verify-targets.ps1
#    → 66 个 typeof(X)+"成员名" 目标逐个核对 0.114 元数据：全部存在

# 4) 安装脚本自身
pwsh -File .\install.ps1 -Apply -ModsDir <临时目录>
#    → 6 个文件落地，装进去的 dll 与 dist 哈希一致（True），临时目录已删

# 5) 一条命令跑完全部（清单 / config / 构建 / 安装 / 工程配置 / 反射目标 / 材料重生成）
pwsh -File .\tools\selfcheck.ps1 -IncludeRefs
#    → 15 项用例全 PASS（exit 0）；任何一项 FAIL 会非 0 退出并打印原因
```

⚠️ `missing=0` 本身**不是**"语义正确"的证明——对着当前 `sts2.dll` 编译，天然不可能产生悬空引用。
它证明的是"不再有签名级断裂"；真正的语义风险由第 3 步（名字型目标）和 `docs\COMPAT-0.114.md` 里逐条的人工判断兜。

## 已经装在游戏里了

工坊版本已不在（用户已退订），本轮已 `install.ps1 -Apply` 装到：

```
D:\Steam\steamapps\common\Slay the Spire 2\mods\LocalParty\   (6 文件, dll 哈希与 dist 一致)
```

## 还欠什么 / 已知限制

- **没有实机验证过**（用户要求不要启动）。首次进游戏请留意：选人界面新增的 Solo Party 按钮、进二层的幕间切换、商人/宝箱/奖励的轮转、F1–F6 与 Tab 切人。
- 反射是按**名字**找私有成员（`_localPlayerId` / `_votes` / `_predictedVote` / `_currentRound` / `_merchantDialogue` 等）。已用 `DumpApi` 的元数据快照逐个核对存在，但**改名不会报错、只会静默降级**；游戏更新后先跑 `tools\verify-targets.ps1`。
- `RequireEveryLocalPartyMemberToEndTurnPatch` 实际打在 `CombatManager.AllPlayersReadyToEndTurn()`（无参版）上，
  而回合推进循环调的是私有带参重载 —— 这是上游既有设计（详见 `docs\COMPAT-0.114.md` 第四节）。
  原版推进条件本来就要求全员结束回合，所以功能不缺；要不要再补一层属于**行为变更**，需要你点头 + 实机验证。
- 场景子节点路径（`"Portrait"` / `"Hitbox"` / `"Deck"` 等）无法静态核对，代码里都做了 null 检查，缺了就是该功能不生效而不是崩。
- **Blitz（暴走）模式**的宝箱是两轮：本模组只串行化第一轮，第二轮回落到原版"非本地球员随机投票"的行为。
- 不支持在线多人；存档与该模组绑定，继续存档前别禁用。
- 手牌叠加显示（其他队员手牌半透明置后）**没做**——早先谈过，本轮没碰。

## 怎么回滚

```powershell
Remove-Item -Recurse -Force 'D:\Steam\steamapps\common\Slay the Spire 2\mods\LocalParty'
# 想用回工坊版就重新订阅 3770627684
```

源码工程本身与游戏无关，删掉 `mods\LocalParty\` 不影响 `LocalPartyPlus\` 里的任何东西。

## 文件

```
LocalPartyPlus\
  LocalPartyPlus.csproj       net9.0 + Godot.NET.Sdk 4.5.1，引用 ..\_refs\game\{sts2,0Harmony}.dll
  nuget.config                离线包源（..\_refs\nuget-feed，与 还不够难 同一套）
  build.ps1                   编译 + 组装 dist\LocalParty\（dll/pdb/pck/manifest/config/LICENSE）
  install.ps1                 装到 mods\LocalParty\（默认 dry-run，-Apply 才复制；装完验哈希）
  src\
    Core\                     ModEntry / PartyConfig / PartyRuntimePoller（F1–F6、Tab、切换按钮）
    Party\                    PartyController / LocalPartyTreasureCoordinator
    Patches\Combat|Choice|Rewards|Treasure|Map|Misc\   19 个 Harmony 补丁
    Ui\                       NSoloPartySubmenu / CombatUiRebinder / PassiveUiRebinder / MerchantUiRebinder / MainMenuIntegration
    Compat\GlobalUsings.cs    Godot 嵌套类型的 using static（反编译产物没带外层限定名）
  mod\mod_manifest.json       模组清单（version v0.8.0 / min_game_version 0.114.0）
  mod\config.ini              默认配置
  vendor\LocalParty-v0.7.6\   上游原件（dll/pck/pdb/manifest/config/LICENSE，哈希与工坊一致）
  _decompile\LocalParty\      原始反编译输出（37 文件，保留以便对照）
  _decompile\sts2-api.txt     sts2 0.114 类型/成员快照（DumpApi 产物，10736 类型/0 枚举错误，验证反射名用）
  _decompile\LocalParty.il.txt  原 DLL 的 IL 清单（查字符串常量的唯一权威来源）
  _decompile\game\            常用类型单文件反编译（NGame / Player / RunManager / RunState / 两个 Synchronizer）
  tools\verify-targets.ps1    重跑"名字型目标"核对（78 个目标，0 缺失才算过）
  tools\verify-changes.ps1    把 dist 的 dll 反编译回来，断言这一轮 7 处改动真的编进去了
  tools\decompile-refs.ps1    重新生成上面这些反编译/元数据材料（-Full 连全量 sts2 源码一起出）
  tools\selfcheck.ps1         一条命令证明全部改过的东西（15 项用例，-IncludeRefs 连材料重生成）
  docs\COMPAT-0.114.md        逐条漂移记录 + 游戏更新后怎么重查
```

## v0.9.0：自己的组建界面 + 四个手感修复

### 1) 新界面（替换上游 UI）

`src\Ui\NPartyBuilderScreen.cs`（新文件，`NSoloPartySubmenu.cs` 已删除，备份留在同目录 `*.removed-*`）。
照多人邀请面板的视觉语言自己画：暗红渐变底、左上大标题「你目前是唯一的玩家！」、一行一个角色
（头像 + 可改名输入框 + 职业名 + **✕ 踢出**）、底下一排 **「+ 创建新角色」**（对应多人界面的「邀请」）、
右侧难度下拉 + 返回/开始。

- 角色来源：`UnlockState.Characters` 里 `IsPlayable` 的，按 Id 排序
- 「+ 创建新角色」弹出自己画的角色网格（`GridContainer`），点谁加谁；满 6 人自动禁用
- ✕ 踢人最少保留 1 人（1 人 = 普通单人局）
- 返回按钮自己实现（`NSubmenuStack.Pop()`），不再依赖 `res://scenes/ui/back_button.tscn`（日志里本来就 warn 未缓存）

顺带修掉一个上游坑：`PartyController.CreateParty` 以前在"用户只建 1 个角色"时会继续按
`config.ini` 的 `size` 自动补人；现在组建界面选了几个就是几个。

### 2) 切人后顶栏不跟随（遗物栏还是上一个人的）

根因不是单选人路径漏了 rebind，而是**各调用点自觉调用**这件事本身不可靠（奖励、商店、自动切人都各有出口）。
改法：

- `PassiveUiRebinder` 自己记 `BoundNetId` + 遗物/药水**内容指纹**；
- `PartyRuntimePoller` 每 33ms 兜一次底：发现 `LocalContext.NetId != BoundNetId` 就强制重绑。
  这样无论谁切的人、走哪条路径，顶栏（遗物/药水/血量/金币/牌库/立绘）都会在下一帧跟上。

### 3) 回合开始自动拉回队长（打断思路）

`PartyController.OnTurnStarted` 原来无条件切到"第一个活着的队员"。改为：**当前操控的队员还活着就不动**，
只有他死了（或找不到当前操控者）才顺势切到下一个活着的人。

### 4) 切换时抽搐 / 卡牌跳动

`CombatUiRebinder` / `PassiveUiRebinder` 原来每次 `SwitchTo` 都把能量球、牌堆、手牌、立绘、遗物栏**全部拆了重画**。
现在每个部件都记指纹（绑定到谁 + 手牌内容 + 遗物/药水内容），内容没变就跳过；战斗结束时清缓存
（战斗 UI 会被原版重建，缓存必须失效）。

**诚实说明**：真正切到另一个角色时，手牌和能量球仍然必须换一次（不同角色的能量球是不同场景），
做不到零抖动；本轮去掉的是**冗余/重复**的重建，以及回合开始那次无谓的整屏重画。

### 5) 放弃时播死亡演出

`LocalPartyAbandonPatch` 原来 `RunManager.OnEnded(false)` 之后直接 `ReturnToMainMenuAfterRun()`（黑一下就回主菜单）。
现在拿到 `PostRunProgressUpdateResult` 后走 `NRun.Instance.ShowGameOverScreen(result)`
——即战败时那条路（关地图/顶盖 → 推 `NGameOverScreen`），所以你看到的是完整的阵亡结算演出。
只有拿不到结果时（OnEnded 抛异常）才退回原来的直接回主菜单。

### 验证（静态，未启动游戏）

```
build.ps1                       → 0 警告 0 错误
tools\selfcheck.ps1             → 14 项全 PASS（含装进游戏后 6 文件哈希一致）
tools\verify-targets.ps1        → 78 个名字型目标 missing=0
tools\verify-changes.ps1        → 7 项结构断言：把 dist 的 dll 反编译回来核对
                                  （OnTurnStarted 保留当前操控者 / CreateParty 不按 config 补人 /
                                   OnCombatEnded 清缓存 / ResetTransientFlowState 清两套 /
                                   Poll 兜底顶栏 / 新界面在、旧界面不在 / 放弃走 ShowGameOverScreen）
dll sha256 = 01E4AE8F68573E520CAAF90AB54A1E838959D4E57F6748CB542AA3E13C0F8F91  (= mods\LocalParty\ 里那份)
```

⚠ 本轮改的全是**运行时行为与 UI**，静态验证只能证明"能编译、引用齐、产物一致"，
界面观感、切人抖动、遗物栏跟随、阵亡演出都需要你进游戏实测。

### 回滚

`git`-less 的做法：`dist\LocalParty\` 与 `mods\LocalParty\` 是同一份产物；
要退回上一版把 `src\Ui\NSoloPartySubmenu.cs.removed-*` 改回 `NSoloPartySubmenu.cs`，
`MainMenuIntegration` 里 `NPartyBuilderScreen` 改回 `NSoloPartySubmenu`，再 `build.ps1` + `install.ps1 -Apply`。

## v0.11.x：回归原版流程后的三个真 bug（都是我在抄原版时丢东西）

原始设计是"原版多人流程一个像素不改，只在开局那一步转成单机扩人"。抄的过程里丢了三处细节，
全部由实测暴露：

### 1) 从角色选择退回模式选择 → 画面在、点不动（卡死）

原版 `NMultiplayerHostSubmenu.StartHostAsync` 的结构是：

```csharp
loadingOverlay.Visible = true;
try { ... start host ... stack.Push(screen); }
catch { 弹 NetErrorPopup; throw; }
finally { loadingOverlay.Visible = false; }   // ← 我抄的时候把这句丢了
```

我原来的实现只在 `catch` 里收遮罩，**成功路径永远不收**。于是进角色选择后，底下那张模式选择
界面上仍盖着一层全屏 `_loadingOverlay`，它吃掉所有输入 —— 退回来就是"界面正常但点不动"。

修法：`LocalPartyVanillaHostPatch.StartLocalHostAsync` 补上 `finally { loadingOverlay.Visible = false; }`。

### 2) 房间里的「邀请 / 创建新角色」按钮不显示

原版 `NInvitePlayersButton`：

```csharp
public void Initialize(StartRunLobby lobby) { _startRunLobby = lobby; UpdateVisibility(); }   // ①先算可见性
private void UpdateVisibility() { _container.Visible = _startRunLobby != null
        && PlatformUtil.SupportsInviteDialog(_startRunLobby.NetService.Platform); }           // ②平台=None → 隐藏
```

我们的 ENet 本地房 `Platform == None` → `SupportsInviteDialog(None) == false` → 容器被关。
我原来的补丁只在 `Initialize` 的 postfix 里 `Bind(lobby)`，**而 UpdateVisibility 早在这之前就跑完了，
之后再没有人调它**，所以 `IsActive` 永远为 true 也太晚。

修法：postfix 里 Bind 完立刻主动 `ForceShow(button)`（设置 `_container.Visible = true` 并把文案改成
「创建新角色 / Create character」），同时保留 `UpdateVisibility` 的 postfix 兜后续调用。

### 3) 退房后仍握着已清理的房间引用

退回模式选择时原版会 `OnSubmenuClosed → lobby.CleanUp(true)`，但 `LocalPartyRoom.Lobby` 还指着它，
`IsLocalRoom` 也还是 true；下一次点「创建新角色」会往一个已清理的房里加人。

修法：新增 `LocalPartyLobbyCleanUpPatch`（postfix `StartRunLobby.CleanUp`）→ 如果清理的就是我们绑的那个房，
`LocalPartyRoom.Reset()`。

顺手：`ModEntry` 里写死的 `v0.7.6 bootstrap` 日志改成读程序集版本（之前日志和清单对不上，排障时误导过我）。

### 4) 点「创建新角色」有反应了但界面不长行（v0.11.3）

日志里 `Added local party member id=2 slot=1` 一直有 —— 数据加了，界面没动。原因：`StartRunLobby` 通知界面
走的是**两条独立的路**（看原版 `AddLocalHostPlayerInternal`）：

```csharp
StartRunLobbyPlayer? result = TryAddPlayerInFirstAvailableSlot(...);
if (result.HasValue) {
    LobbyListener.PlayerConnected(result.Value);   // ← 界面走这条
    this.PlayerConnected?.Invoke(result.Value);    // ← 其它订阅者走这条（房间里没人订阅）
}
```

而 `NRemoteLobbyPlayerContainer.Initialize()` **只遍历一次** `lobby.Players`，从不订阅 `PlayerConnected` 事件；
它靠 `LobbyListener`（= `NCharacterSelectScreen`）被点名，再由
`NCharacterSelectScreen.PlayerConnected → _remotePlayerContainer.OnPlayerConnected` 长出新行。

我只发了事件 → 零订阅者 → 什么都不发生。修法：`RaisePlayerConnected/Disconnected` 里补上
`lobby.LobbyListener?.PlayerConnected(player)` / `RemotePlayerDisconnected(player)`（顺序同原版：先 listener 后事件）。

**这一步之后立刻暴露的下一层问题**（已在 v0.11.4 处理，见下条）：原版 `SelectCharacter` 最后一句是
`_lobby.SetLocalCharacter(character)` —— 它只给「本机玩家」选角色。新加的成员拿的是默认角色（Ironclad），
所以当时开局会是三个 Ironclad。

### 5) 每个队员单独选角色（v0.11.4，选了方案 A）

原版多人里每台机器只看自己的屏，所以角色卡天生只写「本机玩家」。我们用「编辑对象」顶替这个概念：

- 新增 `LocalPartyRoom.EditTargetNetId`（默认 = 房主自己）；加人成功后自动指向新成员，行一出现就是高亮。
- `LocalPartyRowClickPatch`（postfix `NRemoteLobbyPlayer._Ready`）：成员行接 `GuiInput`，左键点击 →
  `SetEditTarget(row.PlayerId)` → 行变暖色（`Modulate`，不新增任何控件）+ 原版角色网格 `Select()` 跳到该成员当前职业。
- `LocalPartyCharacterAssignPatch`（prefix+postfix `NCharacterSelectScreen.SelectCharacter`）：
  prefix 存下本机玩家原角色；postfix 若编辑对象不是本机，则
  **先** `ChangeCharacter(编辑对象, 点的那张卡)`、**再** `ChangeCharacter(本机, 存下的角色)` 恢复。
  写入走原版私有 `StartRunLobby.ChangeCharacter(playerId, character, isRotatingDread)` —— 它更新
  `Players[i].character` 并 `LobbyListener.PlayerChanged(...)`，所以行上的职业名/头像、角色卡上的
  「已被选择」标记全由原版自己刷新。
- `Suppress` 防重入：我们自己用代码 `Select()` 角色卡时会再进一次 `SelectCharacter`，要挡住，否则会误改一次。

`ChangeCharacter` 是 private → 反射调用；名字变了会在日志里报错（`ChangeCharacter(id=…) failed`）而不是静默。

### 6) 踢出（✕）从来没挂上 + 「准备」只认房主 + 选角色看起来只改房主（v0.11.5）

三个不同病因，日志一眼能分开：

**a) ✕ 按钮从来没出现过。** 上一版在 `NRemoteLobbyPlayerContainer.OnPlayerConnected` 的 postfix 里遍历
`((Node)__instance).GetChildren(false)` 找行 —— 但原版是 `_container.AddChildSafely(row)`，
`_container = GetNode<Container>("Container")`，**行是那个内层 Container 的子节点**，
在容器本身上遍历直接子节点永远找不到行，所以按钮一次也没创建过。
改成 postfix `NRemoteLobbyPlayer._Ready`（`__instance` 就是行），并跳过房主自己那一行；
踢人后若被踢的是编辑对象，回落到房主。

**b) 「准备」一直只写房主。** 原版 `StartRunLobby.SetReady(bool)` 里写死
`Players.FindIndex(p => p.id == NetService.NetId)` —— 只操作本机玩家。
新增 `LocalPartySetReadyPatch`（prefix `SetReady`）：编辑对象不是房主时改成
`SetReadyFor(lobby, 编辑对象, ready)`，复刻原版三件事 —— 写 `Players[i].isReady`、
`LobbyListener.PlayerChanged(...)`（行上的"已准备"才会亮）、
再调原版私有 `BeginRunForAllPlayersIfAllReady()`（全员就绪 → 原版开局 → 我们的 `StartRunPatch` 转单机扩人）。

**c) 点准备后界面会锁死。** 原版 `OnEmbarkPressed` 在多人房里点完准备就把整个角色网格 `Disable()`、
只留「取消准备」，等别人准备 —— 单屏模型下这会挡住"接着给下一个人准备"。
新增 `LocalPartyEmbarkPatch`（postfix `OnEmbarkPressed`）：原版照常跑完（Act1、新手引导弹窗都保留），
然后把角色按钮/返回键重新 `Enable()`、「等待其他玩家」面板收起、`取消准备` 置灰。
**这是本轮唯一有意偏离原版的地方**，理由是本地小队没有"别人那块屏"。

**d) 「选角色只改房主的角色」。** 日志证明写入是对的：

```
[LocalParty] Assigned DEFECT to local party member id=4.
[LocalParty] Assigned FOOL   to local party member id=3.
```

问题在视觉：我的 postfix 最后又调了 `SelectCharacterButton(localCharacter)` —— 把网格**选回本机角色的卡**，
于是点完卡画面弹回房主的职业，看着就像"只改了房主"。改成网格停在刚点的那张卡（= 编辑对象的卡）。

### 7) 「点成员行会顺手改掉房主的角色」+ 切人可见性（v0.11.6）

**a) 真 bug：`Suppress` 挡不住原版。** `LocalPartyRowClickPatch` 点行时会调
`SelectCharacterButton(成员的角色)` → `NCharacterSelectButton.Select()` → **原版 `SelectCharacter` 照常执行**，
它最后一句 `_lobby.SetLocalCharacter(character)` 就把**本机玩家**的角色改成了那名成员的。
我在 prefix/postfix 里用 `Suppress` 只挡了自己的写入，没挡原版。结果：点一次行，房主的角色被换一次；
之后再点卡片改别人，回弹的就是"被污染过的房主角色"——看起来像"选角色只改房主的"。
修法：`Suppress` 分支里也把本机角色改回点击前保存的值；并且 postfix 不再回调 `SelectCharacterButton`（防重入）。

**b) 「切了谁」看不出来。** 用原版多人顶栏头像条（`NGlobalUi.MultiplayerPlayerContainer`）当指示器：
队伍 >1 时调原版 `Initialize(runState)` 把它建出来；点头像 → `PartyController.SwitchTo(那名角色)`；
当前操控者 `OnCreatureHovered()` 保持高亮（原版自己的高亮状态），其余 `OnCreatureUnhovered()`。零自绘。

**c) 「准备」状态看不到 / 要再切一下才回来。** 代码里没有任何地方会清 `isReady`
（全仓只有 `OnEmbarkPressed` / `OnUnreadyPressed` 两处调 `SetReady`），所以先把证据抓下来：
`SetReadyFor` 现在会打印整个房间的快照 —— `Local party member id=X ready=Y. Roster: id=1:IRONCLAD/ready=True, …`。
下次复现请把这一行连同前后几行给我。

### 8) 手牌彻底不重建 + 切到谁谁就是"本地玩家"（v0.11.8）

**a) 上一版其实还在重建。** 我只是把"重建"改成了"重建后立刻摆位"，牌还是新 `NCard`（默认在界面 0,0），
而且 `RefreshIfDesynchronized` 一旦判成失同步就 `ResetBinding + SwitchTo` → 又重建一次。
奇巧（Sly）、指定消耗这类牌每次手牌数量变化都会踩到 → 反复抽搐。

**现在照原版搬牌**：`CombatUiRebinder.SyncHand`
- 不属于新玩家的牌：`hand.Remove(model)`（原版只摘 holder）→ 牌节点放回 `NCombatRoom.Ui`；
- 新玩家缺的牌：`NCard.FindOnTable(card)` 复用桌面上同一张牌的节点，找不到才 `NCard.Create`；
- 搬完 `SnapHandIntoPlace`（`HandPosHelper` 的最终位置 + `SetScaleInstantly` + 直接写 `Position`）。
`RefreshIfDesynchronized` 的修复路径改成调 `SyncHand`，不再 `SwitchTo`；`ClearHand` 已删除。

**b) 「切到谁，谁就是队长」= 所有缓存了本地 id 的地方都要跟着改。** `RunManager` 上 14 个 synchronizer，
其中 7 个把本地玩家 id 缓存在 `_localPlayerId`（Event / Flavor / OneOff / RestSite / RewardsSet / Reward /
TreasureRoomRelic）。`RewriteSynchronizerLocalPlayerIds` 现在扫 `RunManager` 的全部成员（属性+私有字段），
重写所有带 `ulong _localPlayerId` 的对象，并打印
`Rewrote the cached local player id on N synchronizer(s) → X`（字段改名时这里变 0，能立刻发现）。

### 9) 角色卡上 P1/P2 图标重叠（v0.11.7）

原版 `NCharacterSelectButton.RefreshPlayerIcons` 只按人数增删 `%PlayerIconContainer` 的子节点，
**不做排布** —— 它假设同一职业不会被两个人选（原版多人禁止重复职业）。我们允许同职业，
而新成员的默认职业原本也是 Ironclad，于是两个图标叠在同一个点。
两处一起改：新成员默认挑一个**房里没人用**的职业（`PickUnusedCharacter`）；
万一仍同职业，`LocalPartyPlayerIconLayoutPatch` 把多于 1 个的图标横向摊开（只动原版那几个 TextureRect）。

### 10) 给队员选人时房主"跟着一起选" + 准备按钮切回来就消失（v0.11.10）

**a) 源头改道，不再"先写给房主再改回来"。** 上一版是 postfix：
原版 `SelectCharacter` 结尾 `_lobby.SetLocalCharacter(character)`（写死本机玩家）→ 我再把房主改回旧值、
把这张卡写给队员。那一瞬房主真的被改了（行上一闪），切回房主时又自动跳回原角色 —— 就是用户说的
"添加 P2 选人时会带着 P1 一起选择，切回 P1 后又自动切回原角色"。

现在 `LocalPartySetLocalCharacterPatch`（prefix `StartRunLobby.SetLocalCharacter`）：
编辑对象不是房主时，直接把这次写入改道到编辑对象（`ChangeCharacter(编辑对象, 角色)`）并 `return false`，
房主从头到尾没被碰过。旧的 `LocalPartyCharacterAssignPatch`（postfix + `Suppress` + 保存/恢复）整段删除。

**b) 「准备」按钮按编辑对象刷新。** 原版 `OnEmbarkPressed` 会把「确认」按钮 `Disable()`；
之后切回没准备的房主时没人再启用它，于是"准备按钮不存在"，点一下角色卡才回来
（`SelectCharacter` 里会 `_embarkButton.Enable()`）。
新增 `LocalPartyEmbarkPatch.RefreshEmbarkState(screen)`：编辑对象已准备 → `Disable()`，未准备 → `Enable()`。
`SetEditTarget`（切人）和 `SetReadyFor`（准备完）都会调用它。

**c) 我自己的图标排布补丁已删。** 上一版为了不重叠去动原版 `%PlayerIconContainer` 的子节点位置，
结果把新加玩家的图标挤出可视区。现在只保留"新成员默认挑一个没被占用的职业"，原版图标位一个像素不动。

**d) 左上角"打出牌的留痕"。** `SyncHand` 把不属于当前操控者的手牌节点 re-parent 回 `NCombatRoom.Ui` 时
没有还原位置 —— 节点落到 Ui 原点（屏幕左上角）就一直留在那儿。现在记住 `GlobalPosition` 再还原，
并 `Visible = false` + 打 `LocalPartyParkedCard` 标记；切回这名角色复用该节点时恢复可见。

### 11) 真正的漏写：`lobby.LocalPlayer` 不跟人走（v0.11.11）

前面几版我一直在改"这张卡写给谁"，但**界面判断"我是谁"用的是 `StartRunLobby.LocalPlayer`**：

```csharp
public StartRunLobbyPlayer LocalPlayer => Players.Find(p => p.id == NetService.NetId);   // 永远等于 socket 房主
// NCharacterSelectScreen.RefreshButtonSelectionForPlayer(player)
if (player.id == _lobby.LocalPlayer.id) return;        // ← 房主的选择永远不算"远端"
```

所以：房主的选择被画成"本地金色图标"，新成员的才算"远端图标"——看着就是
**给 P2 选人时 P1 也跟着选**；而两个图标挤在同一张卡上时又会重叠/看着像丢了。

现在 `LocalPartyLocalPlayerPatch`（prefix `get_LocalPlayer`）让 `LocalPlayer` 等于**当前编辑对象**，
并新增 `LocalPartyRoom.SocketOwner(lobby)` 专门返回"真正的 socket 房主"。凡是需要"真身"的判定
（`SetLocalCharacter` / `SetReady` 的改道条件、踢人时跳过谁、加人时用谁的 unlockState、
开局时选谁当 leader）全部改用 `NetService.NetId` / `SocketOwner`，避免和"编辑对象"互相踩。

### 12) 死代码按"删"处理（v0.11.11）

- `_boundHandSignature`：手牌不再按签名重建后它只写不读 → 连同 `ResetBinding` 里的赋值一起删；
- `PartyAvatarRow.ForgetCurrent`：无人调用 → 删；
- 更早删掉的：`ClearHand`、`Suppress`、`_savedLocalCharacter`、`LocalPartyCharacterAssignPatch`、
  `LocalPartyPlayerIconLayoutPatch`（整个文件）。
- `tools\verify-changes.ps1` 新增 **「没有留死的实现（删掉而不是禁用）」**：只要产物里再出现
  这些符号就 FAIL —— 防止以后又"注释掉当禁用"。

### 13) 幽灵玩家（空行占位）的根因：v0.11.7 的"自动换职业"（v0.11.17 删除）

v0.11.7 我加过 `PickUnusedCharacter`：加人后自动把他换成"房里没人用"的职业。它跟原版的建人顺序冲突：

```
TryAddPlayerInFirstAvailableSlot(...)  → 新成员的 character 已经是 Ironclad（原版写死）
RaisePlayerConnected(...)              → 界面立刻按这份数据建行
PickUsed/ChangeCharacter(...)          → 我再去改职业（ChangeCharacter → LobbyListener.PlayerChanged）
```

第一次点击时第二步生效、第三步没赶上（第一次会话日志里就缺 `Assigned …` 那行），
那一行就停在"行已建、职业没写进去"的状态：`NRemoteLobbyPlayer.RefreshVisuals` 读不到职业标题，
整行空白但占着一个槽；而 `EditTargetNetId` 已经指向它 —— 所以能给他选人、却点不回他。
之后每次加人/踢人，这个空壳还会因为数据与行不同步而"复活"/顶位（表现为幽灵变成 P5）。

**处理：整段删除**（用户要求，也是对的：从没要求过自动分配职业）。
`AddMember` 现在只做两件事：`TryAddPlayerInFirstAvailableSlot` → `RaisePlayerConnected`。

顺带按同一轮回复把人数上限从 6 改回**原版 4**（房间面板就是按 4 行设计的，5 人起会溢出、
邀请按钮叠到行上）。

### 验证（静态，未启动游戏）

```
build.ps1  -Clean         → 0 警告 0 错误
install.ps1 -Apply         → 装进 mods\LocalParty\，dll 哈希一致 True
tools\verify-changes.ps1   → 24 项结构断言全 PASS（新增：finally 收遮罩 / Bind→ForceShow 顺序 / CleanUp→Reset /
                              LobbyListener 通知 / 日志版本串 / 队员选角色的写入顺序与不回弹 / ✕ 挂在行上 / 准备重定向 / 准备后不锁死网格 / 头像条切人 / 搬牌不建牌与留痕清理 / synchronizer id 重写 / LocalPlayer 跟随编辑对象 / SetLocalCharacter 改道 / 准备按钮刷新 / 无死代码 / 清单版本合法）
tools\verify-targets.ps1   → 88 个名字型目标 missing=0
dll sha256 = 6F5E58A3424BABEA68A25DD59D6BDEE699EBED79B7EA56D4B1A435402F8574E2  (v0.11.18：删掉自动换职业；人数上限回到原版 4)
```

**负向对照**（证明断言真的在判东西，不是恒真）：
`tools\verify-changes.ps1 -Dll vendor\LocalParty-v0.7.6\LocalParty.dll` → 11 项全 FAIL，exit 1。

⚠ 卡死这一条我只能证明"产物里的遮罩一定会在 finally 里收掉"，**它是不是唯一原因需要你进游戏复测**：
退回模式选择 → 看能不能点；进角色选择 → 看「创建新角色」在不在、点了会不会多一行。

### 14) v0.11.19：抽牌/手牌残片/星辉/奖励/商店/钥匙（含 Act4 心脏模组）

输入：用户进游戏后报的六条 + 后来补的"心脏模组"。每条都有 log 或反编译证据。

**a) 第一回合抽牌动画被跳过 + 屏幕下方一块白色残片**

log 证据：
```
[WARN] [LocalParty] Repairing stale hand UI for player 1: 4 displayed, 5 in model.   ×7（约 1.2 秒内）
[ERROR] Tried to free object <Control#N> (NCard) back to pool …
[ERROR] Tried to add duplicate card CARD.CINDER (#N) to hand! Holder already exists which has the same node.
```
两处根因：
1. `RefreshIfDesynchronized` 是**数个数**判定。原版 `NPlayerHand` 里正在拖动/排队等出牌的牌，
   holder 被 reparent 到 `NPlayerHand` 自己身上（`_holdersAwaitingQueue`），不在 `CardHolderContainer`，
   数量永远差 1 → 每 5 帧"修"一次 → 一修就去 `NCard.FindOnTable` 把**待出牌队列**里的牌抢进手牌（d 条同源）。
2. `Rebind` 开场第一次绑定（`_boundNetId == null`）无条件 `SyncHand` + `SnapHandIntoPlace`；
   `SnapHandIntoPlace` 直接 `Position = 目标` + `SetScaleInstantly`，而抽牌动画就是 holder 平滑滑到槽位 →
   被一摆就"跳"完。被摘下的牌只 `Visible = false` 挂在 `NCombatRoom.Ui` 上，而 `NCard` 自己在
   `UpdateVisuals`/池子复用里会把 `Visible` 设回 true → 那张"动画中途缩放 0.2"的牌挂回屏幕下方 = 白色碎片。

改法：判定改成按模型（`HandIsStale` 逐个问 `hand.GetCardHolder`，跳过 `IsAwaitingPlay`）+ 20 帧等待窗口；
`Rebind` 只在真的对不上时才搬；**删除** `SnapHandIntoPlace`；新建牌节点先落在牌堆位置
（`PileType.GetTargetPosition`，同原版 `CreateCardNodeAndUpdateVisuals`）；收起的牌改为**离开场景树**
（`Park` = 打 meta + `RemoveChildSafely`，切回来 `TakeParked` 复用）；战斗结束 `Parked.Clear()`；
`SyncHand` 加 `IsInPlayQueue` 保护。

**b) 在 P1 的奖励界面切到 P2，P2 替 P1 选奖励**

原版 `RewardsSet.Offer()` / `CardReward.OnSelect()` 都用 `LocalContext.IsMe(Player)` 决定弹不弹，
`NRewardButton` → `SelectLocalReward` 只认 `LocalPlayer`；我们切人改了 `LocalContext`，但已弹出的界面不跟着换。
同时 log 里 4 次 `All rewards have been taken, but the rewards set is not complete on the backend!`
说明上一轮的 `SequentialPartyRewardsPatch`（自己生成 + `Room` 置 null + 逐个 `Offer`）弄乱了后端记录。

改法：**删除** `SequentialPartyRewardsPatch` 与 `RewardProceedOwnerPatch`，回到原版
`CombatRoom.OfferRoomEndRewards`（它本来就会给每个玩家 `BeginRewardsSet`）；新增 `PartyRewardsFlow`：
切人时收掉别人的 `NRewardsScreen`（只 `Remove`，**不完成**它的 set），上一个操控者正在选牌时给
`NCardRewardSelectionScreen._completionSource` 一个 `SetResult(null)`（等价取消；直接销毁会吃
`TaskCanceledException`），再 `ShowScreen` 新操控者后端没领的那一份，并先收掉已领按钮
（`Reward.SuccessfullySelected`）；谁还有没领的一律以奖励栈为准（`PendingSetFor`）。
新增 `LocalPartyRewardsProceedPatch`：按「继续」时还有队员没领就先切过去并拦下退房。

**c) 商店：买完自动轮到下一位**

`PartyMerchantFlow` + `LocalPartyMerchantProceedPatch`（prefix `NMerchantRoom.OnProceedButtonReleased`）。
原版那一下是 `RunManager.Proceed()`；现在记下"这个人买完了"，还有没买的就 `SwitchTo`
（库存切换沿用 `MerchantUiRebinder`）+ 原版全屏文字报人，全员买完才放回原版。

**d) 打牌后某张牌被挤到屏幕右下角外侧** —— 同 a)：修复循环从队列里抢牌，队列不知道，
那张牌停在队列槽位（右下角）被摆到屏幕外。现在按模型判定 + 20 帧 + `IsInPlayQueue`，这条路径没了。

**e) 切到储君，星辉不显示**

`NStarCounter.ConnectStarsChangedSignal` 里 `_isListeningToCombatState` 一旦 true 就永不回落，
而 `Initialize(player)` 不处理"同一节点换人" → 界面是新角色、事件还挂上一个人。
另外原版 `NCombatUi.Activate`：
```csharp
if (me.Character.ShouldAlwaysShowStarCounter) EnergyCounterContainer.SetPosition(new Vector2(100f, 806f), keepOffsets: true);
```
给"总有星辉"的角色把能量球右移让位 —— 我们换到储君时没做，星辉就落在球底下/屏幕边。

改法（`RebindStarCounter`）：`DetachStarListener`（按事件类型反解 handler 再 `-=`，并复位
`_isListeningToCombatState`）→ `Initialize(player)` → 清掉上一个人留下的 `star_gain_vfx`
（星辉自己的节点全是 Control，`Node2D` 子节点就是残留）→ `PlaceEnergyCounter` 照原版右移/复位 →
数字从新角色真实值起算。

**f) 结束回合自动换人后切不回刚结束的那个人**

`PartyRuntimePoller` 每 33ms"他还准备着就切走"一直在生效：按 F1 切回刚结束回合的人，下一帧又被踢走。
改法：**删除** `AutoSwitchEndedPlayer`，自动换人只挂 `CombatManager.PlayerEndedTurn`
（`PartyController.OnPlayerEndedTurn`，每人每回合一次）。死亡仍由 `OnPlayerDied` 处理。

**g) Act4 心脏模组：P2 拿齐钥匙，门还是「需要全部 3 把钥匙」**

反编译工坊 `3747537811\Act4Heart.dll` 的 `KeyDoor`：
```csharp
internal static bool EveryoneHasAllKeys() {
    foreach (Player player in RunManager.Instance.State.Players)
        if (player.GetRelic<EmeraldKey>() == null || player.GetRelic<RubyKey>() == null || player.GetRelic<SapphireKey>() == null)
            return false;
    return true;
}
```
它要求**队伍里每一个人**都拿齐三把钥匙；我们钥匙各自拾取（log 里 P1/P2 两边都是 `SUCCEED_LOCKED`），
所以不是"它读了 P1 的钥匙"，而是"它读了全队、发现有人没有"。
改法：`PartyKeyShare` 开局给每个队员挂 `Player.RelicObtained`，谁拿到类型名以 `Key` 结尾的遗物，
就按原版 `RelicCmd.Obtain<T>(player)` 给其他还缺这把钥匙的活着的队员各发一份
（`_mirroring` 防递归、`HasKeyOfType` 防重复）。多人本来就是这个队伍共有一套钥匙。

> "让本地玩家在游戏眼里是货真价实的联机玩家"这条没做，也做不到：假 peer 满足不了
> `ActionQueueSynchronizer`（前面几轮已确认）。心脏这件事的真因是上面的"全员都要有钥匙"，
> 该补的是钥匙的队伍语义。

### 验证（v0.11.19，静态，未启动游戏）

```
build.ps1 -Clean            → 0 错误；1 个警告（SequentialRestSiteChoicePatch 的 CS8605，本轮未改动的文件）
install.ps1 -Apply          → 已装进 mods\LocalParty，dll 哈希一致 True
tools\verify-changes.ps1    → 30 项结构断言全 PASS
tools\selfcheck.ps1         → 名字型目标 checked=109 missing=0；结构断言 + 反向对照 PASS
dll sha256 = 53D888D760E33ED04624D6151351FFD6874F30E4F229DB409B38F40A9D349D72  (v0.11.19)
```

负向对照：`-Dll vendor\LocalParty-v0.7.6\LocalParty.dll` → 30 项 FAIL，exit 1。

⚠ 静态只能证明"发出去的二进制里是这套逻辑"。抽牌动画、奖励界面换人、商店轮换、储君星辉、心脏门
都需要进游戏复测，而且**当时运行的进程还是旧 dll，必须重启游戏**才生效。

### 14b) v0.11.20：手牌被挤出屏幕 —— 我上一轮的解释站不住，改成"自愈 + 取证"

用户反馈：**这个 bug 出现之后切一次人就回来了**。这条直接否掉我 14-d 的归因——
卡在"待出牌队列"里的节点不会因为一次重排就回来；能被 `RefreshLayout` 修好的，
只能是**还在 `CardHolderContainer` 里、只是目标位置被推到外面**的 holder。所以：

- 真因**未知**（我没有能证明它的证据，不再猜）；
- 但你实测的解法是可复现的：切人 → `Rebind` → `ForceRefreshCardIndices()` → 原版按
  `HandPosHelper` 重排整手。所以把它做成自动的 `CombatUiRebinder.GuardHandLayout`：
  每帧比"holder 实际位置"和 `HandPosHelper.GetPosition(当前张数, i)`，连续 20 帧（≈0.66s，
  抽/打牌动画 0.25s 不会误判）偏离 >300px 就 `ForceRefreshCardIndices()`；
  同时打一行
  `Hand card squeezed out of place: slot i/n CARD.X at (x,y) (expected (x,y), Npx off)`，
  下次出现时日志直接指认是哪张牌、差多少 —— 再据此找把它推出去的那一步。
- 顺带说明：用户看到现象时游戏进程仍是 00:41 启动的旧 dll（0.11.18，带 `SnapHandIntoPlace`
  和每 5 帧修复的那套），重启后才切到本轮逻辑。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` 31 项全 PASS（新增"手牌被挤到屏幕外：自动重排 + 取证"）；
`install.ps1 -Apply` 哈希一致；dll sha256 = 4A3F569D9AB32EC63402FD3CA0ED8099C779B7E0785003463A02678F8E0BE095（v0.11.20）。

### 14c) v0.11.21：牌节点被释放后，修复路径会一起死掉（"牌消失，怎么刷都不回来"）

**先确认一件事**：用户报这轮现象时，log 里只有一条加载记录
`[INFO] [LocalParty] Loaded LocalParty v1.0.0.0 bootstrap`，而 0.11.19 起会打印 `v0.11.xx.0`
（csproj 加了 `<Version>`）。进程 00:41 启动，0.11.19 是 01:36 才装进去 —— 所以这轮他在测的
**仍是 0.11.18**，也就是带 `SnapHandIntoPlace` + 每 5 帧"修复"的那一版。判断新逻辑之前必须先重启。

**但"刷新也救不回来"这条有具体的机制可指**：老 session 里出现过
`[ERROR] Tried to free object <Control#N> (NCard) back to pool`。节点被释放后 holder 里留着的是
已释放引用，`holder.CardNode.Model` 会抛 `ObjectDisposedException`，而它在 `SyncHand` / `HandIsStale`
的外层 `catch` 里被吞掉 → **整次搬运中断**，那张牌不管切多少次人都补不回来。

改法：

- 统一用 `ModelOf(holder)` 取模型：校验 `IsInstanceValid`，异常兜住，拿不到就返回 null；
- `HandIsStale` / `GuardHandLayout` 不再直接读 `CardNode.Model`；
- `SyncHand` 摘牌循环逐个 holder `try/catch`，坏 holder 直接 `RemoveCardHolder` 丢掉，
  并由后面的补齐循环按模型重建，同时打
  `Dropping a hand holder whose card node is gone (N shown, M in model); rebuilding that card.`

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` 33 项全 PASS（新增
"牌节点被释放后不会把修复路径一起带走"）；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS；dll sha256 = 2E3D131575AB56CA51BC2614C90BDB13079B411462FA8F176A1CB7594978B9DE（v0.11.21）。

## 架构决定：队员不是"假联机 peer"（2026-11-30 用户拍板 A 方案）

用户提过"加入的本地玩家得在游戏眼中是货真价实的联机玩家"，要求按这个理念重构。查证后的结论与决定：

1. **引擎自己把"一个真人 + 若干陪练"写成受支持路径**。`RunManager.IsSingleplayerOrFakeMultiplayer` 的注释原文：
   > Sometimes, for testing, we add dummy players through the bootstrapper. In those cases, we still want
   > end turn and other functions not to wait for multiple players, because there's only one acting player.

   该标志 = `NetService.Type == NetGameType.Singleplayer`。把它改成 Multiplayer 会让结束回合、房间切换、
   动作队列全部开始等一个永远不会有输入的远端 peer。

2. **队员在数据层已经是真玩家**：`RunState.Players` 每人独立 NetId；引擎自己的日志可见
   `Queue for player 1/2 is empty`、`EVENT.KEY_DOOR began for player 1 … for player 2 …`、
   `Received vote … from player 2 (slot 1)` —— 动作队列、事件、地图投票都按人跑。

3. **单进程只有一个 `LocalContext`**。真实联机每个客户端一个进程、各自一个 LocalContext；
   单进程里做 loopback 网桥也只会有一个"我是谁"。所以"每个队员都被当成本机玩家"在单进程内不可达，
   现在的切人（改写 LocalContext + 各 synchronizer 的 `_localPlayerId`）就是能做到的等价物。

4. 已查实的既有 bug 没有一件由"玩家不够真"引起：心脏是模组要求**全员**有钥匙（`EveryoneHasAllKeys`），
   奖励是 `LocalContext.IsMe` 不跟人走，手牌是我们自己的搬牌逻辑。

**决定：维持单机扩人（A 方案）**，按系统逐个补；接受代价——硬要求 `NetService.Type == Multiplayer`
或真实 peer 连接的模组无法满足。若遇到这种模组，先反编译它、按它的具体调用点补（如 Act4Heart 那样）。

### 14d) v0.11.24：按官方文档改手牌节点管理（Node Pooling）+ 删战前提示

**官方文档是存在的**（用户指出，我上一轮说"没有公开 modding 文档"是错的）：

- BaseLib Wiki：<https://alchyr.github.io/BaseLib-Wiki/>
- 社区教程（含网络章节）：<https://tutorials.sts2modding.com/>
- 入口：<https://github.com/Alchyr/ModTemplate-StS2/wiki/Modding-Basics>

**Node Pooling 原文**（`/docs/utilities/pooling.html`）：

> Slay the Spire 2 uses its `NodePool` class to pool the instantiation of commonly reused models, such as `NCard`. …
> if your node implements `IPoolable`, you always use `NodePool.Get<NodeType>()` to obtain new instances, and your
> node is always removed from the scene tree through MegaCrit's extension methods defined in `GodotTreeExtensions`
> like `FreeSafely` … These extension methods return any `IPoolable` removed from the scene tree to the pool.

源码核对（`Helpers/GodotTreeExtensions.cs`）：

```csharp
public static void RemoveChildSafely(this Node parent, Node? child) { if (child != null) … parent.RemoveChild(child); }   // 只摘，不回收
public static void QueueFreeSafely(this Node node) {
    if (node as IPoolable is { } poolable) { node.GetParent()?.RemoveChildSafely(node); Callable.From(() => NodePool.Free(poolable)).CallDeferred(); }
    else node.QueueFreeSafelyNoPool();
}
```

**结论**：`NCard` 是 `IPoolable`。上一版 `Park` 用 `RemoveChildSafely` 把节点摘下来藏着（不回池），
等于绕开池子：节点泄漏，而且原版某些路径（tween 回调 / 清理）仍持有该节点再 `QueueFreeSafely` →
`NodePool.Free` 二次释放，正好对上日志里的 `Tried to free object <…> (NCard) back to pool` 与
`Attempted to free invalid ID`，也解释了"牌消失且切人救不回来"。

**改法**：`Park` / `TakeParked` / `Parked` / `LocalPartyParkedCard` 全部删除。摘牌即
`cardNode.QueueFreeSafely()` 交回池；缺牌 `NCard.FindOnTable` 找不到就 `NCard.Create`（从池里取，
不实例化场景），新节点先落在牌堆位置再滑进手牌。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` 34 项全 PASS（新增"手牌节点按官方文档交回 NodePool"，
并把 `LocalPartyParkedCard` / `TakeParked` / `Park` 列入死符号黑名单）；`install.ps1 -Apply` 哈希一致；
dll sha256 = 3C8163B6EE81B9E31D2B85A8E521B071988AD26E6DBE532A61EEE940DCD7990E（v0.11.24）。

### 14e) 联机语义：官方网络文档怎么说（对应"真联机 peer"之争）

`tutorials.sts2modding.com` 的 Network & Multiplayer 章（`/en/docs/04-ritsulib/04-31-network-multiplayer/`）原文要点：

- 游戏是 **host-client** 模型：host 持有权威状态，client 发请求，host 裁决后广播。
- `NetGameType`：`None | Singleplayer | Host | Client | Replay`。
- `INetGameService`（`RunManager.Instance.NetService`）提供 `NetId / IsConnected / Type / SendMessage<T>(…, playerId) / RegisterMessageHandler<T>` 等。
- **ActionQueueSynchronizer**：client 不能直接执行动作，必须先发 `RequestEnqueueActionMessage` 给 host，
  host 校验后入队并回 `ActionEnqueuedMessage`，client 收到确认才执行 —— 否则两端状态会分叉。

对照本项目：我们的队员是"单进程里的额外 Player"（`NetService.Type == Singleplayer`，
引擎注释明确这是"加 dummy players"的受支持路径，见 `RunManager.IsSingleplayerOrFakeMultiplayer`）。
要让每个队员都成为"真 peer"，就得在单进程内为每个队员跑上面那套 host↔client 往返 —— 文档里
`INetGameService` 的 `NetId` 是**进程级**的单值，`LocalContext` 也是进程级单值，所以单进程里
同一时刻只能有一个"本机玩家"，这与我们现在的切人等价。用户已拍板**维持 A 方案**（单机扩人 + 按系统补），
本节作为该决定的文档依据留档。

### 14f) v0.12.0：拿用户的实机日志当证据（队员不是"远端玩家" + 横幅重复/读盘）

这一轮不再只靠读反编译猜，先把用户 2026-11-30 02:05 那局的
`%APPDATA%\SlayTheSpire2\logs\godot.log`（16334 行）当证据源统计了一遍：

| 关键词 | 次数 | 说明 |
| --- | --- | --- |
| `Loaded LocalParty v0.11.21.0` | 1（8254 行） | **这一局跑的是 v0.11.21**，v0.11.22–24 的改动当时根本没加载 |
| `Rewrote the cached local player id` | 146 | 切人 73 次，全部命中 14 个 synchronizer |
| `Merchant inventory switched to local party member N` | 10 | 商店换人**是通的** |
| `Merchant: member 1 is next in the shop.` | 1（13008 行） | 「继续」→ 轮到下一位，补丁进到了商店分支 |
| `Ignored party switch while a card play/selection is active.` | 3 | 出牌/选牌途中按切人键被挡（预期行为） |
| `Failed to switch` / `Could not switch` / 任何异常 | 0 | 我们自己的代码这一次没抛过异常 |
| `Attempted to free invalid ID` | 46 | 全部出现在 `Steamworks shutdown` / `DisposablesTracker.OnGodotShuttingDown` 之后 —— 退游戏时的关闭噪音，**不是**白色残片的来源 |
| `Asset not cached: res://scenes/vfx/vfx_fullscreen_text.tscn` | 5 | 切人横幅每次同步读盘 |

据此做的三处（第四处见"待定"）：

**① 队员不是"远端玩家"**（`src/Patches/Combat/PartyCreatureLocalPatch.cs`，新文件）
原版 `NCreature._Ready`：
```csharp
bool flag2 = Entity.IsPlayer && !LocalContext.IsMe(Entity);
_isRemotePlayerOrPet = flag2 || flag;
if (_isRemotePlayerOrPet) { _stateDisplay.HideImmediately(); }   // 血条直接藏
```
`OnFocus` 里还有一句 `GetCreatureNode(me?.Creature)?.SetRemotePlayerFocused(true)`，
而 `SetRemotePlayerFocused(true)` 做的是 `_stateDisplay.AnimateOut()` —— **把本机那条血条藏掉**。
这条链正好解释用户报的"P2 血条有时被隐藏、晃一下才回来"（悬停 P2 时反而是 P1 的血条消失）。
处理：对局内所有队员（含队员的宠物）清掉 `_isRemotePlayerOrPet` 并补一次
`AnimateInStateDisplayForCombatStart()`；之后 `OnFocus/OnUnfocus`、`StartReviveAnim`、
`AnimateInStateDisplayForCombatStart` 全部自动走本机分支，不必逐个方法改。

顺带：`UpdateInteractability` 里 `Entity.IsPet && !LocalContext.IsMe(Entity.PetOwner)` 会让
**队员的宠物永远不可交互**（`Hitbox.MouseFilter = Ignore`、血条 `Visible=false`）。只放宽这一条，
其余照原版（怪物自身不可交互那条保留），走原版 `SetIsInteractableInternal` 而不是自己摆属性。
未在实机验证（这一局没有带宠物的角色），标为待验。

**② 商店横幅连弹两次**：`TryAdvance` 里 `SwitchTo(showMessage: true)` 弹一条，
后面又补了一条 `ShowPartyNotice` —— 日志 13006/13007 就是两行 `P1: P1`。删掉补的那条
（`ShowPartyNotice` 本身还有 3 处调用，保留）。

**③ 切人横幅同步读盘**：`NFullscreenTextVfx.Create` 走 `PreloadManager.Cache.GetScene(path)`，
未命中就当场读盘。加 `WarmBannerScene()`：`AssetCache.ContainsKey` → `GD.Load<PackedScene>` →
`AssetCache.SetAsset`，在 `ArmForRun`（开局）和 `ShowSwitchMessage` 里各兜一次。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **38 项全 PASS**（新增 4 条，分别卡
`_isRemotePlayerOrPet` / `SetIsInteractableInternal` / `TryAdvance` 里不许再出现 `ShowPartyNotice` /
`WarmBannerScene` 的 `SetAsset`）；反向对照 `-Dll vendor\LocalParty-v0.7.6\LocalParty.dll`
→ 37 项 FAIL、exit=1（证明这些断言确实能区分新旧产物）；`install.ps1 -Apply` 哈希一致 True。
dll sha256 = `04C7D5F85938E7868F5C5FCCF84F9FA634D42646341CF1797D940E180B69ACCD`（v0.12.0）。

另外把运行中的版本号写进了左下角「切换队员」按钮的悬停提示（`LocalParty v0.12.0.0`）：
实机出问题时悬停一下就直到这局跑的到底是哪一版 dll —— 这一轮最大的坑就是
用户 02:05 那局加载的是 `v0.11.21.0`（日志 8254 行），我上一轮装的 v0.11.24 根本没进到进程里。

**待定（没有代码证据就没有结论）**：
- 「远程类怪物攻击 P2 出现"向上分"的特效」。已排除：`NDamageNumVfx` 的兜底位置
  （`viewport*0.25/0.5` 只在 `IsMe(target)` 且 creature 节点缺失/不可交互时触发，而玩家的
  `IsInteractable` 恒为 true）；`GetSideCenter(CombatSide.Player)` 只被 `MechaKnight` 和
  煤气弹（`GasBomb`/`LivingFog` → `NGaseousImpactVfx`）用到，那是原版多人"按整侧中心"的写法，
  不是我们引入的。
- 战斗中的白色残片（此前归因于星辉特效和"自行藏牌"，两处都已改掉，仍需实机复验）。

### 14g) v0.13.0：界面按人独立（不再"同一性"）+ 头像条跟随 + 奖励选完就切

用户给的原则（这一轮的设计依据，写在最前面）：
> 不要"同一性"，要**独立界面**；同一性会造成别的 bug，比如让 P2 直接跳过事件。
> 应该**和联机一样等待其他玩家做出决策**。

所以这一轮不是"把界面收掉了事"，而是**按人记账**：谁开的界面记在谁名下，切人时各归各的。

**① 地图界面归属（`src/Party/PartyScreenFlow.cs`，新文件）**
原版 `NMapScreen.Instance` 是全局单例，切人后 newcomer 直接继承上一个人的地图；更硬的后果在
`MapSelectionSynchronizer.PlayerVotedForMapCoord`：
```csharp
if (_votes.All(p => p.HasValue && p.Value.mapGenerationCount == MapGenerationCount) && Type != Client)
    MoveToMapCoord();
```
**全队都投了票才移动**。谁的界面被吞掉、谁的票没投出去，整队就不动 —— 对应用户实测的"P2 卡在…"。
做法：`NMapScreen.Open/Close` 后各补一条归属记录（`MapOpenFor`），切人时
不属于新操控者的收掉（`Close()`）、属于他的 `Open(isOpenedFromTopBar: true)` 补回来。只调原版公开接口。

**② 投票不再顺手切人**
旧的 `LeaderOnlyMapSelectionPatch` 在投票前缀里 `SwitchTo(队长)` —— 玩家操控 P2 投票时被静默抢回 P1，
界面/归属全跟着变，就是"同一性"串台的来源。现在改成
`PartyScreenFlow.WithLeaderAsLocalPlayer(队长, …)`：只把 `LocalContext.NetId` 临时指向队长（决定动作归属），
`finally` 还原，**不碰界面、不碰操控权**。

**③ 头像条只显示当前操控者那一格**
用户截图那两个框要求"操控哪个角色，哪个框就显示"。`PartyAvatarRow.SetCurrent` 里
`Visible = (state.Player == current)`；容器是竖排，隐藏格子不占位。重建头像条后把 `_currentNetId`
置空，保证新格子会重新设一次可见性。

**④ 奖励"选完"就轮到下一个人**
`NRewardsScreen.RewardCollectedFrom → UpdateScreenState()`：最后一个按钮被领走且 `_isTerminal` 时
置 `IsComplete = true`。新增 postfix：`IsComplete` → `TryAdvanceToNextMember()`。
按「继续」那条路（`ProceedFromTerminalRewardsScreen`）保持不变，两条路都在。

**商店（用户报的"选完自动切换没做"）—— 日志证明这条是通的**：
```
10991: Merchant: proceed by 1, shopped=[1], next=2.
10992: Rewrote the cached local player id on 14 synchronizer(s) → 2.
10993: Merchant inventory switched to local party member 2.
10994: P2: P2
10995: Merchant: member 2 is next in the shop.
10997: Merchant: proceed by 2, shopped=[1,2], next=none.
```
按下「继续」→ 自动切到 P2（横幅 + 库存切换）。**待用户确认**：这一步的"自动"是不是指"不用按继续"。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **43 项全 PASS**（新增 4 条）；反向对照
`-Dll vendor\…v0.7.6\LocalParty.dll` → 这 4 条全部 FAIL（不是空转）；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS。dll sha256 = `1CCD2DE6873E198DF62411E0ED9A9E49B58699917BCCB95D953BD559E8D4CF09`（v0.13.0）。

**还欠**：deck/pile/事件/休息点这些界面还没做按人记账（这轮只做了用户报的地图）；
事件"每人各选一次"是否与联机一致还需逐系统核对（下一步就查 `EventSynchronizer`）。

### 14h) v0.15.0：三条语义修正（事件/火堆闸门、升幕每人确认、队长=当前操控者）+ 卡牌投影

用户给的三条规则，逐条落地：

**① 事件/火堆：已完成选择的队员不能再切过去**（`src\Party\PartyDecisionFlow.cs`，新文件）
用户原话："事件/火堆你可以改成无法切换到已经完成选择的玩家位即可，模组自身有兜底"。
判定依据（0.114）：
- 火堆 `RestSiteSynchronizer.GetOptionsForPlayer(player).Count == 0` = 这个人已经选完（`GuardRestSiteExit` 同样按它判）。
- 事件 `EventSynchronizer.GetEventForPlayer(player).IsFinished`；共享事件（`IsShared`）则看 `GetPlayerVote(player)` 是否已有票。
闸门只加在**玩家主动切人**的三条路上：`SwitchToSlot`（F1–F6）、`SwitchToNextAvailable`（Tab，改成"跳过"而不是停住）、
头像点击（`TrySwitchByUser`）。自动流程（奖励轮换/商店轮换/换幕/死亡兜底）走 `SwitchTo`，不受闸门影响。

**② 升幕：每人自己确认（旧实现是队长替全队就绪）**
旧 `LeaderOnlyActChangePatch` 已删除。原版 `ActChangeSynchronizer` 要 `_readyPlayers.All(x => x)` 才 `MoveToNextAct()`，
而 boss 奖励界面按「继续」走的就是 `SetLocalPlayerReady`（`NRewardsScreen.OnProceedButtonPressed` 的 flag2 分支）。
现在：本机确认后 → 替**已经死亡**的队员确认（本机没法替他按按钮）→ 若还有活着的队员没确认，把操控权交给他
（他还能领自己的 boss 奖励）。日志：`Act change: member N still has to confirm …`。

**③ 队长 = 当前操控的角色（不是固定 0 号）**
`LeaderOnlyMapSelectionPatch` 重写：只把**当前操控者**这一票复制给其他队员，**同一帧**补齐
`_votes.All(...)` → `MoveToMapCoord()` 立即执行（地图节点不需要等票数）。不再 `SwitchTo`、也不再临时改写
`LocalContext.NetId`（那两个都是"同一性"串台）。`PartyScreenFlow.WithLeaderAsLocalPlayer` 随之删除。

**④ 卡牌投影**（`src\Ui\PartyHandProjection.cs`，新文件）
照抄工坊 ShowPlayerHandCards（反编译 `_decompile\mods\ShowPlayerHandCards`，说明 `docs\REF-TEAMMATE-VIEW.md` B 节）：
`NCard.Create(model, ModelVisibility.Visible)` + `Scale = 0.22` + `MouseFilter = Ignore`（鼠标穿透，点它不会当成出牌）
+ `UpdateVisuals(PileType.Hand, CardPreviewMode.Normal)`；贴在**可见头像格**正下方，每个队员一行，按内容指纹
（牌 id + 是否升级）变化才重建；只在战斗里显示；退局 `Reset()` 清节点。首版定位/缩放是拍的，观感需要看画面再调。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **46 项全 PASS**（新增 4 条：地图不等票、升幕每人确认、
事件/火堆闸门、卡牌投影）；反向对照 `-Dll vendor\…v0.7.6\LocalParty.dll` → 44 项 FAIL；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS。
dll sha256 = `42352EBFF655A313AAE533BDE1AA8250DF2B7B525599ED2CBDCE1302D7883473`（v0.15.0）。

**还欠**：卡牌投影的观感（位置/缩放/是否要在头像条右侧而不是下方）需要看实机；
deck/pile 界面还没做按人记账。

### 14i) v0.16.0：卡牌投影改版（位置/大小/间距/全部牌）+ 宝箱分配看当前队长

- **卡牌投影**：锚点从"头像格右下"改成**整条头像容器的底边**再 +10px（用户：之前压住了血条）；
  缩放 `0.22 → 0.38`、卡间距 `6 → 14`（可分辨、为后续拖动留手感）、显示上限 `8 → 10`（手牌上限就是 10）；
  队员之间按行往下排（每行 = 卡高 + 18px）。仍然鼠标穿透、按内容指纹重建。
- **宝箱分配**：`LocalPartyTreasureCoordinator` 不再固定从 `players[0]` 开始。
  新增 `BuildOrder(runState, startSlot)` 按"当前操控者的槽位"起轮转，`_order[0]` 就是同步器的本地玩家；
  `Prepare` 里那句 `SwitchTo(players[0])` 已删（它会把操控权抢回 P1）。新增 `PartyController.CurrentPlayer`
  作为"队长 = 当前操控者"的统一出口。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **47 项全 PASS**；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS。dll sha256 = `B144D6E0C5DEC53210C91302CE26100383B08E36BA6CC3E3AEB685D81110A69C`（v0.16.0）。

**这一轮没做（有明确原因，不是漏）**：
1. **切人立即显示"另一个人遇到的事件"**（开局先古赐福那种）。`NEventRoom.Create(EventModel, runState, isPreFinished)`
   在房间进入时**绑定一份 EventModel**，`_event` + `_connectedOptions` 都是按那份事件连的，没有任何 rebind 接口 ——
   要做"切到 P2 就显示 P2 那份事件"，等于替新本地玩家**重新进入一次事件房间**（重放 `Create` + 换掉
   `NRun.Instance.EventRoom`），必须单独一轮做并且实机验，不能顺手改。
2. **投影可拖动/直接打出**（不用切人打组合技）。出牌走 `NPlayerHand`/`NHandCardHolder` 的拖动 +
   以**那张牌的主人**为 owner 的动作入队，需要在投影里复刻一条"以别的队员为 owner 的出牌通道"。
   这是独立功能，风险点在"非本机 owner 的动作入队是否被原版接受"，必须单独做 + 实机验。

### 14j) v0.16.2：宝箱残留 session 自愈 + 投影改锚到可见头像格底边

- **宝箱**（用户日志 03:29 那条 `[ERROR] InvalidOperationException: Attempted to start new relic picking
  session while one was already occurring!`，栈顶是 `BeginRelicPicking_Patch4 → TreasureRoom.EnterInternal`）：
  原版 `BeginRelicPicking` 只在 `_currentRelics != null` 时抛，而清空它只有 `EndRelicVoting` /
  `CompleteWithNoRelics` 两个口。上一间宝箱没走完发放（切人/中途离开）就会把下一间宝箱直接打死。
  新增 `ClearStaleSession`：`BeginRelicPicking` 之前若 `_currentRelics != null` → 反射调原版
  `EndRelicVoting()` 清理并打日志 `Treasure: cleared a relic picking session left over…`。
- **卡牌投影**：锚点从"整条头像容器的底边"改成**可见头像格自身底边 +6px**（容器的 `Size` 是撑开的，
  底边会掉到屏幕很下面，v0.16.0 的定位就是错在这里）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **48 项全 PASS**；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS。dll sha256 = `6E0A60B1D0904F4A29CE6980FA8072F1A3E7E0FF86276C219789405706BA4D04`（v0.16.2）。

**下一轮从这里接**（事件按人重建，也就是用户说的"开局缓存"）：
`NRun.EventRoom` 是只读计算属性（`_roomContainer.CurrentScene as NEventRoom`），换事件只能换场景：
`NEventRoom.Create(EventSynchronizer.GetEventForPlayer(newLocal), runState, isPreFinished:false)`
→ `NRun._roomContainer.SetCurrentScene(newRoom)`。**两个已知坑**，必须先解决再动手：
1. `NEventRoom._Ready` 里 `if (_event.Node != null) throw "Tried to create event room, but event already has a node!"`
   —— 换回来时旧事件模型上的 `Node` 是否已被清掉要确认，否则切回 P1 会直接抛；
2. 旧房间 `_ExitTree` 会 `_cts.Cancel()` 并解订阅 `_event.StateChanged`，`SetupLayout` 是 async（含 0.2s 等待），
   切得太快会落在半初始化状态。
所以这条必须带"失败即回退到旧房间"的护栏 + 实机验证，不能裸上。

### 14k) v0.19.0：按"每个队员 = 一个本地客户端"重构三处流程（方针见 docs/PLAN-VANILLA-FLOW.md）

用户给的总方针：**整局游戏都按原版多客户端流程跑，我们只做"换本机是谁 + 决策完交给下一个人"**。
凡是自己发明流程的地方都是 bug 来源。这轮改三处：

**① 宝箱：回到原版投票轮**（`LocalPartyTreasureCoordinator` 重写）
原版 `BeginRelicPicking` → 每人投票 → 集齐 `AwardRelics` → `EndRelicVoting`；`VoteForDummyPlayers` 只给
"bootstrapper 加进来的假玩家"随机投票。旧实现自己排轮次、自己调 `OnPicked`，某个回合没走到 `AwardRelics`
就留下 `_currentRelics != null`，下一间宝箱 `BeginRelicPicking` 直接抛（用户 03:29 的日志）。
现在：挡掉 `VoteForDummyPlayers`（我们的队员不是假玩家）+ 某人投完票后把"本机"换成下一位没投的队员
（`OnPicked` postfix）→ 全票由原版结算，session 必然被 `EndRelicVoting` 清掉。
`PickLocalPartyTreasurePatch`（拦 `PickRelicLocally` 的那层）删除；`ClearStaleSession` 只作为
"玩家中途离开宝箱"的自愈。

**② 事件：每人自己做决策**（`LeaderEventChoicePatch` 重写）
- 非共享事件：原版 `ChooseOptionForEvent(LocalPlayer, i)` 只作用在本机那一份 `EventModel` 上，
  所以先给**事件真正的主人**执行，再把操控权+事件房间交给下一位没做完的队员（原有机制保留）。
- 共享事件：原版本来就是**投票**（`_playerVotes`，全票后 host 随机取一票 `ChooseSharedEventOption`）。
  旧实现把队长的选择串行套给全队（`ApplyChoiceSequentially`），把投票语义抹平了 —— 删除。
  现在 `Prefix` 对共享事件直接 `return true` 交回原版；新增 `AfterSharedVote` 只做"投完交给下一位"。
- 切人时显示谁的事件：新增 `ShowEventFor(player)`（挂进 `PartyScreenFlow.OnLocalPlayerChanged`），
  就地重绑房间（标题/描述/选项/信号），并挡住"正在跑的一串决策"防插队。

**③ 结束回合：全员结束才轮到敌人**
原版 `private AllPlayersReadyToEndTurn(CombatTurnState)` 在 `IsSingleplayerOrFakeMultiplayer` 分支里
**直接 return true** —— 谁按结束回合都能把全队带进敌人回合。旧补丁挂的是 public 无参重载，
而内部调用点（832/979/1534 行）走私有重载，等于没生效。现在挂私有重载（`TargetMethod`），
按联机语义算：`CurrentSide == Player && 所有队员(死亡的算结束)都已结束`。

顺带：火堆补丁里"全员选完再切回 `players[0]`"的兜底删掉（队长 = 当前操控者，不该硬切）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **50 项全 PASS**；反向对照上游 dll 48 项 FAIL；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS。
dll sha256 = `0CEB247AE32017EA0614F42376336BBC1CF782B285EBF17B0E7181807BFF54DE`（v0.19.0）。

### 14l) v0.20.0：界面归属扩到"看牌界面"

牌库 / 抽牌堆 / 弃牌堆 / 消耗堆是 capstone 全屏页（`NCardsViewScreen : ICapstoneScreen`），
打开时按当时"本机是谁"的牌堆取内容。换人后还开着就等于替别人看牌，属于同一性。
`PartyScreenFlow.OnLocalPlayerChanged` 里新增 `CloseCapstoneScreen()`：`NCapstoneContainer.Instance.InUse`
→ 调原版 `Close()`（和返回键同一条路径），并打点日志。不自己摆可见性。

验证：`verify-changes.ps1` **50 项全 PASS**；反向对照 49 项 FAIL；`install.ps1` 哈希一致；selfcheck 全 PASS。
dll sha256 = `9BE9AA63B01621D6042627CE38EF5DB87F03EB95BE2D0D4E72C8DDD2E4730745`（v0.20.0）。

### 14m) v0.21.0：切人不再有任何闸门 + 可以撤销别人的结束回合 + 投影下移

用户 04:09 的三条：

**① 切人"随时能切、不受限制"** —— 上一轮加的那道 `PartyDecisionFlow`（事件/火堆里已选完的人切不进去）
**整份删除**；`TrySwitchByUser` 不再过闸门。Tab/切人按钮走 `SwitchToNextAvailable(showMessage, unEndTurn: true)`，
不再跳过"已结束回合"的队员（那只适用于自动换人）。

**② "P1 结束回合后想起还有药没用，切不回来"** —— 根因不是切人被拦，而是切过去以后
`SynchronizeLocalActionState` 看到 `IsPlayerReadyToEndTurn(P1) == true` → 把 `PlayerActionsDisabled` 置为 true，
于是 P1 的界面在、但不能操作。现在主动切人时先调原版
`CombatManager.TryUndoReadyToEndTurn(player)`（结束回合按钮旁边那个"撤销"的同一条路）：
`CanUnEndTurn` 不允许的情况（Void Form / Pael's Eye / 已死亡）尊重原版并打日志。
自动换人传 `unEndTurn: false`，不给别人白送一个回合。

**③ 卡牌投影位置**：从"血条下沿 +6"改成取**血条下沿与屏幕中线（视口高 × 0.5）的中值**
（用户屏幕 1600px，中线 800）。

另外给自动换人加了打点：`Auto-switch: member N ended their turn; handing control …` —— 下一局日志能直接看出
自动换人有没有触发（用户报"自动化全部没了"，这一版还没有证据判断是哪一段）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **50 项全 PASS**；反向对照 49 项 FAIL；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS。
dll sha256 = `1C7496D63C5769802FA15E838EDDFCD037FC417849899E72616FB79DB0E92EE0`（v0.21.0）。

### 14n) v0.23.0：自动接手中断 → 改成事件驱动（不轮询）+ 切人彻底放开

**① 自动接手为什么"全没了"**：不是某一段坏了，是前几轮每重构一次就漏一个系统
（奖励一个 hook、事件一个、火堆一个、换幕一个）。这轮按用户要求**换成统一规则 + 官方时机**：
> 官方文档 RitsuLib「Lifecycle Events」原文：
> *"Use lifecycle events when a mod needs game timing but does not need to own a Harmony patch."*
> https://sts2-ritsulib.ritsukage.com/guide/lifecycle-events

规则只有一条：**当前操控者已经没有待做的决定 → 把操控权交给下一位还有决定的人**。
"还有没有决定"的判定全部读原版数据：
- 事件房：`EventSynchronizer.GetEventForPlayer(p).IsFinished`（共享事件看 `GetPlayerVote(p)`）
- 火堆：`RestSiteSynchronizer.GetOptionsForPlayer(p).Count > 0`
- 奖励：`PartyRewardsFlow.PendingSetFor(p) != null`

时机全部来自游戏自己的 **public event**（不是每帧轮询，也不是我造的）：
`RestSiteSynchronizer.AfterPlayerOptionChosen`、`EventSynchronizer.PlayerVoteChanged`、
`TreasureRoomRelicSynchronizer.VotesChanged`；奖励/换幕没有公开事件，用它们自己方法的 postfix
（`NRewardsScreen.RewardCollectedFrom` / `ActChangeSynchronizer.SetLocalPlayerReady`）。
订阅在 `ArmForRun` 里挂（`PartyAutoAdvance.Hook`），退局解（`Unhook`）。
`PartyRuntimePoller.Poll` 里**不再有任何自动接手**（v0.22.0 那个 Tick 已删除）。

**② 切人彻底放开**（用户 04:20）：删掉 `PartyDecisionFlow` 整份；拖动/选牌中也允许切
（那个人只是"暂停"，牌局状态留在游戏里，不是取消也不是死亡）。

**③ "P1 结束回合后切不回来"**：根因是 `IsPlayerReadyToEndTurn(P1)` 让 `PlayerActionsDisabled` 变 true。
主动切人时先调原版 `CombatManager.TryUndoReadyToEndTurn(player)`（结束回合旁边"撤销"的同一条路），
`CanUnEndTurn` 不允许时尊重原版并打日志；自动换人传 `unEndTurn: false`，不白送回合。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **51 项全 PASS**（含"Poll 里不许出现 PartyAutoAdvance"）；
反向对照 50 项 FAIL；`install.ps1` 哈希一致；selfcheck 全 PASS。
dll sha256 = `78BA8BE68F759D494BD4FC96FAA1396ABF67CD60D82193E46FE8323ED3E51344`（v0.23.0）。

### 14o) v0.23.1：两个真 bug 的根因都是"补丁根本没挂上"（不是逻辑写错）

用户 04:34 的报障：
> bug1：开局的赐福，P1 选好遗物后直接跳到地图 + 进入下一个房间，会直接带着 P2 跳过其原本的流程进入战斗。
> bug2：同 bug1，赐福中 P1 选好遗物发现压根没有转到 P2。

**证据（用户实机日志 `%APPDATA%\SlayTheSpire2\logs\godot.log`，v0.23.0，04:31:53）**：

```
[LocalParty] Auto-advance hooked: rest=False, events=False, treasure=False.      ← bug2
[LocalParty] Loaded LocalParty v0.23.0.0 bootstrap. Party size=3, auto-switch=True
```

整份日志里既没有 `Event: showing …` 也没有任何 LocalParty 的异常 —— 说明那段代码**一次都没执行**。

**根因 ①（bug1 + bug2 的主因）**：`LeaderEventChoicePatch` 里写了 `[HarmonyPrefix]`，
但**类上没有 `[HarmonyPatch]`**。Harmony 的 `PatchAll()` 只挂带 `[HarmonyPatch]` 的类，
缺了就**静默跳过**（不报错、不告警）。于是"事件逐人决策 + 选完交给下一位"整段是死代码：
- 赐福里 P1 选遗物 → 走原版 `ChooseLocalOption` → 只结束 P1 那一份事件 → 界面变 PROCEED；
- 点继续 → `RunManager.Proceed()` → 开地图 → 进下一间房，P2 那份事件从头到尾没人碰（bug1）；
- 也没有任何交接（bug2）。

顺手加的两道防线（都不靠"下次记得"）：
1. `ModEntry.LogPatchSelfCheck`：启动时 `GetPatchedMethods()` 计数 + 对
   `EventSynchronizer.ChooseLocalOption` / `RunManager.Proceed` / `RestSiteSynchronizer.ChooseLocalOption`
   逐个 `Harmony.GetPatchInfo` 查 owner 是不是 `LocalParty`，没挂上就 `Logger.Error`。
2. `verify-changes.ps1` 新增一条**通用**断言：反编译产物里每个 `[HarmonyPrefix]/[HarmonyPostfix]`
   往前的最近 class 声明上方必须有 `[HarmonyPatch]`。这一条能拦住整类"写了没挂"的错误。

**根因 ②（bug2）**：`PartyAutoAdvance.Hook` 挂在 `ArmForRun`，而 `ArmForRun` 在
`RunState.CreateForNewRun` 内部执行 —— 那时 `RunManager.InitializeShared / InitializeRunLobby`
还没跑，`EventSynchronizer / RestSiteSynchronizer / TreasureRoomRelicSynchronizer` **全是 null**，
订阅等于没订（日志 `rest=False, events=False, treasure=False` 就是这三行 null）。
挂载点改到 `SetRun`（`RunManager.Launch()` 的 postfix 里，同步器已建好）；
`Hook` 也不再在"三个都 null"时谎报 hooked，而是打一条"等 Launch 后再挂"。

**③ 用户要求的那道闸门**（「在进入下一个房间前进行一次判断，当确定所有玩家决策做出后放行」）：
补在 `RunManager.Proceed()`（原版注释："indicates the player is ready to move to the next room"，
事件房/商店/火堆/水晶球都从这里出去）——`PartyRoomExitGatePatch` → `PartyAutoAdvance.AllowRoomExit`：
只要还有**别的**队员的事件没结束，就不放行，先把操控权交给他。
为什么必须补：原版联机是靠**地图投票**（`MapSelectionSynchronizer` 要 `_votes.All(...)` 才移动）
把队伍卡在房间里的，而本模组按用户要求让地图节点不等待票数 —— 那道闸被去掉后就得在离房这一步补回来。
边界（写清楚，不含糊）：
- 只拦**别的队员**，绝不拦当前操控者自己（他点继续就是他的决定，拦他等于把人锁死）；
- 切不过去就放行（否则一样会卡死），并打 Warn；
- 只认事件房。火堆原版允许"跳过剩余选项"（`BeforeLocalRestSiteExited` 会清），拦了会把人关住；
  奖励有自己的界面闸门（`PartyRewardsFlow.TryAdvanceToNextMember`）；
- 火堆/宝箱在按「继续」之前就 `SetTravelEnabled(true)`（`NRestSiteRoom:602` / `NTreasureRoom:323`），
  从顶栏地图还能提前走 —— 所以那两处的"逐人"仍靠各自的交接补丁，这一轮不动（改火堆 UI 重绑是另一件事）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **56 项全 PASS**；
反向对照（上游 v0.7.6 dll）**53 项 FAIL**（exit 1，证明断言不是空转）；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS（反射目标 checked=119, missing=0）。
dll sha256 = `EAA9DDA466FC17B7EFEC99935C91CA9B115C0D9663C89C9668E212E6D12453F2`（v0.23.1）。
**验不了的部分**：赐福里"P1 选完自动转到 P2"必须进游戏看日志
`Event: <Event> choice passed to local party member 2.` / `Event: showing Neow for member 2.`；
静态断言只能证明补丁真的挂上了、逻辑在二进制里。

### 14p) v0.23.2：三处界面问题（投影出屏 / 宝箱图标串人 / 选人"房主跟选"）

用户 04:56 的反馈（先表扬这一轮重构：莫名其妙的 bug 与卡顿都消失了），三个具体问题。

**① 卡牌投影压在屏幕左边缘外**（用户补答确认是**左边**，不是右边）
起点是"可见头像格 `GlobalPosition.X` + 6"，而头像格可以贴到 0 甚至负数（容器有负边距/纵向错位），
所以整条投影从屏幕外开始。改成两步夹取，都用视口算：
- `ClampStartX`：左边界至少 32px，右侧 `viewport - 32 - stripWidth` 也不许越界（比屏幕还宽时贴左边）；
- 每条投影按**自己那一把牌**的宽度夹（`StripWidth(count)`），不能一律拿最大值算；
- 真夹了就打一条 `Hand projection: x A → B (viewport …, strip …)`，位置变了才打，不刷屏。

**② 宝箱：队长选完，这件遗物右下角出现所有队员的图标**
根因在原版的"本地预判票"（反编译 `TreasureRoomRelicSynchronizer`）：
```
GetPlayerVote(player) => player == LocalPlayer && _predictedVote != null ? _predictedVote : _votes[slot]
PickRelicLocally(i)  => _predictedVote = { i, voteReceived = true }
```
预判票只在"本地点击 → 动作回包"这段空隙里有意义，**谁的 `LocalPlayer` 是谁的图标就显示它**。
我们交接时把 `_localPlayerId` 换成下一位队员，却没清 `_predictedVote` —— 队长的票就冒充成下一个人的票，
于是这件遗物上出现两个图标；等他们各自选时预判票被覆盖，图标才"走回"自己那件（正是用户描述的现象）。
修复：`AfterPicked` **先** `ClearPredictedVote` 再改 `_localPlayerId` 再 `SwitchTo`；`Prepare`（进宝箱）也清一次残留。
真票已经由 `OnPicked` 记进 `_votes`，清预判票不丢任何信息。

**③ 选人：给新队员选卡时，这张卡显示"2 人"（金色=我，蓝色=被指派的人）**
反编译 `NCharacterSelectButton.RefreshPlayerIcons`：
`数量 = _remoteSelectedPlayers.Count + (_isSelected ? 1 : 0)`，而 **`_isSelected` 只由 `Select()/Deselect()` 改，从不回读 lobby**。
本地小队给新队员选人走的是原版 `SelectCharacter`（先改本机职业，驱动面板/背景动画），我们的 postfix 随后把本机职业改回 ——
数据对了，但那张卡的 `_isSelected` 还是 true，于是多画一个金色图标，看起来就是"房主跟着一起选了"。
修复：新增 `LocalPartyCharacterIcons.SyncSelection`，按 lobby 真值把每张卡的 `_isSelected` 写回并 `RefreshState()`
（原版自己就会 `RefreshPlayerIcons`）。不调用 `Select()`（那会再跑一遍 `SelectCharacter`，把指派目标又改掉）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **59 项全 PASS**（新增 3 条，覆盖上面三处）；
反向对照（上游 v0.7.6 dll）**56 项 FAIL**（exit 1）；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS（反射目标 checked=122, missing=0）。
dll sha256 = `F310B3EA4211B5BA21FC49D78A04AE9AAD3BC006C9E97CC89B8DDA55788376E9`（v0.23.2）。
**验不了的**：三处都是画面观感，静态断言只能证明"这段代码在二进制里、顺序对"；实际位置/图标数量要进游戏看。
可对照的日志：`Hand projection: x … → …`、`Treasure: cleared the previous member's in-flight vote before handing over to member N`、
`Character select: corrected the "who picked this card" icons on N card(s)`。

### 14q) v0.23.3：投影对齐头像左边缘 + 纵向回滚 + 修掉「切人撞上出牌就白切」

用户 05:17：`屏幕高 1600`；最左边那张卡的边要跟**左上角人物头像的左边缘**对齐；纵向回滚上一次改动；整体再往右。

**① 投影横向锚点改成顶栏头像左边缘**
原来锚"可见头像格的 `GlobalPosition.X` + 6"，而头像格会贴到 0/负数（容器有负边距）→ 整条从屏幕外开始。
现在 `AnchorLeft()`：顶栏 `NTopBar.Portrait`（`NTopBarPortrait : Control`）的 `GlobalPosition.X` + `AnchorNudge(8)`，
拿不到顶栏头像再退回头像格左边缘，再退到视口左边距；`ClampStartX` 只拦**右侧**（不再强制 32px，否则会破坏对齐）。

**② 纵向回滚**：撤掉 v0.21.0 §14m③ 那次"血条下沿与屏幕中线取中值"，回到 `头像格底边 + 6`（NOTES 那之前的行为）。

**③ 「卡牌自动化延续失败」**（用户 05:17 日志）：
```
[WARN] [LocalParty] Ignored party switch while a card play/selection is active.
```
人已经切了（`LocalContext` 改完），但 `CombatUiRebinder.Rebind` 整块 `return` ——
能量球/结束回合按钮/牌堆/星辉计数器全留在原来那位身上，直到下一次切人才补上，看起来就是自动化断了。
用户明确要求"随时可切、那位只是暂停"，所以切人不能丢：改成**延后重绑**——记 `_rebindPending` + `_pendingNetId`，
由 `PartyRuntimePoller.Poll` 每拍调 `RetryPendingRebind()`，等出牌/选牌结束立刻按**当前操控者**重绑一次。
`ResetBinding()`（退局/换战斗）一并清掉待办，不会带进下一局。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **60 项全 PASS**（新增 1 条：延后补做链路 + 旧的"Ignored"字符串必须不存在）；
反向对照（上游 v0.7.6 dll）**57 项 FAIL**（exit 1）；`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS（checked=122, missing=0）。
dll sha256 = `158C99AC1139B30463CBE05460647743E7B3069D16F40F3F6AF7D09CB8CBEAEE`（v0.23.3）。
进游戏核对：`Hand projection: x … → …`（真被右侧夹住才有）、
`Combat UI rebind for member N deferred …` → `… applied after the card play/selection finished`。

### 14r) v0.23.4：升幕时 P1↔P2 连跳四次（奖励"已领完但没出栈"被当成待领）

用户 05:30 日志（升幕那一段，去掉 DEBUG 后**只有**这些）：
```
[LocalParty] Act change: member 1 still has to confirm … handing control over.
[LocalParty] Rewrote the cached local player id … → 1      ← P1
[NotEnoughDifficulty] [Gauntlet] 已刷新 1 个合成节点的状态    ← 新幕地图已经在生成
[LocalParty] Rewrote … → 2 / P2
[LocalParty] Rewrote … → 1 / P1
[LocalParty] Rewrote … → 2 / P2
[LocalParty] Rewrote … → 1 / P1
Unloading 29 missed cache assets → main_menu
```
四次连跳之间没有任何别的日志，说明是自激循环，不是玩家操作。

**机理**（`PartyRewardsFlow`）：`TryAdvanceToNextMember` 会在
`NRewardsScreen.RewardCollectedFrom → IsComplete` 的 postfix 里被调用；
而它自己 `SwitchTo → PartyRewardsFlow.OnLocalPlayerChanged → ShowPendingFor → HideAlreadyTaken(对每个已领奖励再点一次
RewardCollectedFrom) → IsComplete → TryAdvanceToNextMember` —— 闭环成立。
平时不触发，是因为玩家领完后 `RewardsSetSynchronizer.CompleteRewardsSet` 会把那份**出栈**；
升幕这个时机的顺序是"奖励全领完 → 立刻按继续 → 换幕"，栈顶那份还挂着（`set.AllRewardsSuccessfullySelected == true`），
`PendingSetFor` 只判了 `stack.Count > 0`，于是两边都认为"对方还有奖励没领"，互相切。

修复（两处都堵，且都不改原版数据）：
1. `PendingSetFor` 排除 `set.AllRewardsSuccessfullySelected`（已全部领完的不算待领）；
2. `TryAdvanceToNextMember` 加 `_advancing` 防重入（`finally` 复位），断掉"自己触发的回调再进来"。
3. 顺手把 `SwitchTo` 加上 `[CallerMemberName]`，日志变成
   `Switching to member N (from <调用方>, slot X).` —— 这类"谁在反复切人"以后不用再猜。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **61 项全 PASS**（新增 1 条覆盖上面三点）；
反向对照（上游 v0.7.6 dll）**58 项 FAIL**（exit 1）；`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS（checked=122, missing=0）。
dll sha256 = `1FA94DF5293A8055060DE384CDE8EFA31CD051145586BA0374A54121154B7218`（v0.23.4）。
**还欠的**：这条判据是从日志+代码推出来的，没有复现验证（升幕要打一整幕）。
下一个升幕请把这三行发我：`Switching to member N (from …)`、`Rewards: member N still has unclaimed rewards`、
`Act change: every controllable member is ready` —— 若还跳，`from` 会直接指出是谁。

### 14s) v0.23.5：卡在最终 BOSS 房间出不了幕（"确认升幕"的唯一入口被我们收掉了）

用户更正 05:31：不是连跳四次的问题，是**两个人都按了继续、奖励界面按流程消失了，人却还在 BOSS 房间里**，
切人本身没异常。

日志只有一条投票（这才是硬证据）：
```
[ActChangeSynchronizer] Local player ready to move to next act
[ActChangeSynchronizer] Player 2 ready to move to next act from 0        ← 全日志仅此一条
[LocalParty] Act change: member 1 still has to confirm … handing control over.
```
`ActChangeSynchronizer` 只有 `_readyPlayers.All(x => x)` 才会 `MoveToNextAct()`；
member 1 这一票永远没来 → 卡死。

**根因**：原版"确认升幕"的唯一入口是**奖励界面上的「继续」**。
我们的奖励界面按人独立（切人就收掉上一个人的界面），member 1 切过去时那份界面已经不存在，
他**没有按钮可按**；而 v0.23.3 之前 `PendingSetFor` 又把"已全部领完、还没出栈"的那份当成待领，
于是界面被反复重建/收掉（就是上一轮那 4 次连跳的来源），按了也不算数。

**修复（v0.23.4 + v0.23.5 合起来才完整）**：
1. `PendingSetFor` 排除 `set.AllRewardsSuccessfullySelected` —— 已领完的不算待领（不再重建界面、不再互切）；
2. `TryAdvanceToNextMember` 加 `_advancing` 防重入；
3. `PartyActChangeFlow.AfterLocalReady` 规则改成：
   - **真的还有奖励没领**的人 → 把操控权交给他（让他自己领、自己按继续）；
   - **没有奖励可领 / 已死**的人 → 替他确认（`OnPlayerReady`）—— 不代领、不代选，只是承认"这里他没别的要做"；
   - 已就绪的跳过（`IsAlreadyReady` 读原版 `_readyPlayers`，不重复投票）。
   旧实现"切到下一位未确认"（`FindNextUnready`）已删 —— 它正是把出幕卡死的那条路。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **61 项全 PASS**（升幕那条断言已按新语义重写，
并要求 `FindNextUnready` 必须不存在）；反向对照（上游 v0.7.6 dll）**58 项 FAIL**（exit 1）；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS（checked=122, missing=0）。
dll sha256 = `0BB94E9D521145A5C4B8774CDA6221588A2B09683406F19E706F8BFCC4B72B9B`（v0.23.5）。
**还欠的**：没能复现（要打到 BOSS），判据来自日志 + 反编译。下次升幕请把这几行发我：
`Act change: member N still has unclaimed rewards` / `Act change: every controllable member is ready (N confirmed automatically)` /
`[ActChangeSynchronizer] All players ready to move to next act, beginning transition`。

### 14t) v0.23.6：按用户给的机理定稿——奖励界面只在按「继续」时换人

用户 05:40 直接给出了完整因果链（比我从日志推的更准）：
> A 领取完奖励后，直接被自动切换流程切换到 B 了，A 的继续没有确认；
> 到达 B 后，B 领完奖励，点击继续后因为少 A 的继续所以卡死。

也就是说 **v0.23.4 / v0.23.5 那两轮绕错了方向**：
- 真正的病根是 `LocalPartyRewardsAutoAdvancePatch`（postfix 挂 `NRewardsScreen.RewardCollectedFrom` 的 `IsComplete`）
  —— "领完就自动切"，把 A 的「继续」这一步直接跳过了；
- 升幕的「确认」只认奖励界面上的「继续」，所以 A 永远缺一票 → 卡死；
- 我上一轮加的"没奖励就替他确认"是在给这个坑打补丁，方向不对，已回滚。

v0.23.6 按用户方案定稿：
1. **删掉** `LocalPartyRewardsAutoAdvancePatch`（一领完就自动切）—— 换人只剩「继续」这一个入口；
2. `PendingSetFor` **回滚**：不再排除 `AllRewardsSuccessfullySelected`，已完成的那份也照样能弹出来
   —— 升幕时他的「继续」按钮就长在那份界面上；
3. `PartyActChangeFlow.AfterLocalReady` **回滚**成"切给下一位还没确认的队员"（死掉的替他确认、已就绪的跳过），
   不再按"有没有奖励"去替人确认；
4. 保留 `SwitchTo` 的 `[CallerMemberName]` 打点（`Switching to member N (from <调用方>, slot X)`）。

闭环随之消失：`ShowPendingFor → HideAlreadyTaken → RewardCollectedFrom` 不再触发任何换人。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **61 项全 PASS**（三条相关断言按新语义重写：
自动切人的补丁类必须不存在、`RewardCollectedFrom` 不许被挂、`PendingSetFor` 不许过滤已完成、升幕必须走 `FindNextUnready`）；
反向对照（上游 v0.7.6 dll）**58 项 FAIL**（exit 1）；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS（checked=121, missing=0）。
dll sha256 = `B2EE518360305C2ED192B6139C53F7C32313DEB2F6770321787F644A3D4D27F2`（v0.23.6）。
进游戏核对：A 领完奖励**不该**自动跳走；按「继续」后出现
`Rewards: member N still has a reward screen to confirm — handing control over.`（`from ProceedFromTerminalRewardsScreen`）；
升幕时 `Act change: member N still has to confirm` 之后应出现
`[ActChangeSynchronizer] All players ready to move to next act, beginning transition`。

### 14u) v0.24.0：按用户决定回滚到 0.23.5 的换人语义（"思路赢了，结果被完爆"）

用户 06:05：
> 我认为，回滚到 23.5 得了。目前的尝试在思路上胜利，但是在结果上被完爆了。

**回滚的是这四处**（全部回到 v0.23.5 的写法）：
1. `LocalPartyRewardsAutoAdvancePatch` 恢复 —— `NRewardsScreen.RewardCollectedFrom` 的 `IsComplete` → 领完就换下一位；
2. `PartyRewardsFlow.PendingSetFor` 恢复"已全部领完（`AllRewardsSuccessfullySelected`）的那份不算待领"；
3. `PartyRewardsFlow.TryAdvanceToNextMember` 恢复 `_advancing` 防重入 + `try/finally`；
4. `PartyActChangeFlow.AfterLocalReady` 恢复"兜底升幕"：真有奖励没领的人 → 交给他；没奖励/已死 → 替他确认；已就绪的跳过。
   （0.23.6 那套"每人自己按继续"删掉 —— 它就是把整队卡在 BOSS 房间的那版。）

**没有回滚的两处**（它们与这套换人规则无关，删掉只会把你报的 bug 还回来）：
- v0.23.7：`LocalPartyCharacterIcons` 只重画"变成选中"的那张卡（少一次整卡重绘，第三方 mod 的 per-card 钩子少跑一轮）；
- v0.23.8/9：`LocalPartyRoom.RequestRowRelayout` + `CancelRowShakes` —— 成员行"添加新玩家后立刻改职业就重叠"。
  根因在反编译里：`NRemoteLobbyPlayer.SetCharacter` 把当前 `Position` 存成 `_originalPosition` 并启动 0.4s 抖动，
  抖动期间 `_Process` **每帧** `base.Position = _originalPosition + vector`，抖完不复位；
  我们一次指派改两行（被指派的 + 恢复房主），新行还没排到位时快照就是排版前的值 → 永久重叠。
  修法 = 指派后 `CancelShake()` + 下一帧 `QueueSort()`。
  要连这两处一起回滚，说一声即可（那就等于严格的 0.23.5）。

**这一轮的教训（写给下一次的我）**：0.23.5 之所以"没这些问题"，是因为那个会话**根本没进大厅**
（`rows+invite=0`、`switches=28`，是接着存档继续打的局内）。而大厅/选人这两条路径在
0.23.0/0.23.1/0.23.2/0.23.6 里的行位置数值完全一致（`y=52/-363` 过渡态 → 终态 `0/72/144`）。
我把"两个会话做的事不同"当成了"两个版本质量不同"，于是按日志推机制、一轮轮改在错误的前提上。
以后凡是要对比两个版本，先比**这两个会话各自走到了哪一步**（有没有进大厅、有没有进局、打了多深），再谈代码差异。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **63 项全 PASS**（三条相关断言按 0.23.5 语义重写）：
反向对照（上游 v0.7.6 dll）**60 项 FAIL**（exit 1）；`install.ps1 -Apply` 哈希一致；
`selfcheck.ps1` 全 PASS（checked=122, missing=0）。
dll sha256 = `3B3132DA58445DB67FFE9D1ED108E000F12CFAF16ED5C0D6B0A74E23E0E5393F`（v0.24.0）。

### 14v) v0.24.4：移除帧耗探针；环境勘察写进 docs\ENV-SNAPSHOT-2026-11-30.md

用户 06:25：「不用了，把探针移出吧，目前能跑就行；帮我勘察环境并写入 md，我打算压缩」。

- 移除 `PartyRuntimePoller` 里的 `ReportPerf` / 计时桩、以及 `PartyHandProjection` 的 `_rebuilds` 计数；
  **保留** 0.24.3 真正有用的那处修复：投影的位置/可见性**只在变化时才写**（`Strip.LastPosition` + 0.5px 容差），
  因为 06:22 的实测是 `projection` 单项 4–16ms、占满 60fps 整帧预算，成因就是每 33ms 无脑写 `GlobalPosition`。
- 环境勘察 + 交接文档：`docs\ENV-SNAPSHOT-2026-11-30.md`
  （工程/版本/哈希、四条验收命令、源码地图、当前换人语义、已确认的原版机制、日志速查、未验证清单、
   下一轮两项任务的前置查证点、版本历史与回滚方式）。
- 下一轮任务（用户指定，先查证再动手）：
  1. 投影卡牌改成**可打出/可使用**，位置移到**手牌上方**（必须复用原版出牌流程与能量校验，不新建拖拽逻辑）；
  2. 药水栏改成**全队共享一条**，上限 = 各人上限之和（先查 `NPotionContainer` 容量来源与 `PotionModel.Owner` 语义）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **64 项全 PASS**（含"探针必须不存在"）；
反向对照 **61 项 FAIL**（exit 1）；`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` 全 PASS（checked=122, missing=0）。
dll sha256 = `6DCC628FB978D0712305AF1F7BEB37D694D9CD0877BB8AD46698846048BA764C`（v0.24.4）。

### 14w) v0.25.0：玩法模式互斥（传统 / 团队）+ 投影牌可打出 + 共享药水栏

> **状态：已封存，未采用。** 用户 07:16 决定「回滚到 06:30 那个版本（v0.24.4），删除死代码」，
> 这一整套代码搬进 `archive\LocalPartyPlus-v0.25.0-team-mode.zip`，主工程回到 v0.24.4。
> 本节保留下来当**以后重做团队模式的施工图**（查证结论、挂点选择、踩过的坑都在这里）。

用户 06:35 一次给了三件事，并按我的提问拍了四个板：

> 「这个模组设置里面加入互斥功能:传统模式与团队模式；传统模式去除卡牌投影,其他玩法不变；
> 团队模式需要重构投影,投影卡牌现在会像手牌,在手牌上方,可以被打出与使用；
> 然后就是药水栏,改成所有人共享一个药水栏位,共享药水栏上限为所有人加起来的上限」

拍板结果：
1. **开关放哪** → 「本身模组里面不是有一个 UI 绘制吗？比如【TAB 键位切换角色】，上面再绘制一个小的【模式切换】」
   ⟹ 就画在右下角「切换队员」按钮**正上方**（-74..-34），不再另起浮层；
2. **投影怎么打** → 「直接以该队员身份打出，不换人」；
3. **共享药水栏范围** → 「只在团队模式生效」；
4. **药水归属** → 「药水在原版多人模式时会有指向谁的，不用管」⟹ 保持 `PotionModel.Owner` 原样，不改存档槽位。

#### 先查证的四条原版事实（都在反编译里逐行对过）

| 事实 | 位置 | 结论 |
|---|---|---|
| `PlayCardAction.OwnerId => Player.NetId`，构造时 `Player = cardModel.Owner` | `GameActions\PlayCardAction.cs:22,48` | 「以别人身份出牌」原版就支持：能量扣 `card.Owner.PlayerCombatState`，动作进 owner 的队列，**不需要换人** |
| 假联机走 `NetGameType.Host` → `EnqueueAction(…, NetId)` → `EnqueueWithoutSynchronizing` → 按 `gameAction.OwnerId` 找队列 | `ActionQueueSynchronizer.cs:161-185`、`ActionQueueSet.cs:108-160` | 队员没结束回合时，他的队列是通的，外来出牌会立刻执行 |
| `NHandCardHolder._Ready` 里 `Hitbox.SetEnabled(false)`，只有 `AnimPosition` 跑到离目标 <200px 才 `Enable` | `NHandCardHolder.cs:398,576-590` | 新建的投影 holder **必须自己开 hitbox**，否则点不动（只设位置不会触发那段） |
| `NMouseCardPlay.CenterCard` 把 holder 摆到 `(屏宽/2, 屏高 - Hitbox高*0.75/2)` | `NCardPlay.cs:326-331` | 证明 **holder 原点在牌心**，所以"手牌最上面那张牌的顶边 = 槽位 y − 半张牌高" |

另外两条踩过才知道的：

- `CardPileCmd.RemoveFromPile` 里 `if (nPlayerHand.IsAncestorOf(node)) nPlayerHand.Remove(model);`
  → 投影牌是 hand 的后代，会走到这里，而原版 `Remove` 找不到 holder 就
  `throw new InvalidOperationException("No holder for card …")`。**必须拦**，否则每次打出投影牌都会抛。
- `NPotionContainer.Initialize` 只摆 `LocalContext.GetMe` 一个人的药水，且 `Add/Discard/RemoveUsed`
  全靠 `potion.Owner.PotionSlots.IndexOf(potion)` 定位槽位 → 共享栏得自己按"各人偏移"摆；
  好消息是 `NPotionPopup` 的可用性判定（`Potion.Owner.CanUseOrRemovePotions`、`creature.Side`）与
  `PotionModel.EnqueueManualUse` 全都以 **owner** 为准，所以"喝别人的药水"零改动可用。

#### 实现

| 文件 | 内容 |
|---|---|
| `src\Core\PartyConfig.cs` | `PartyMode { Classic, Team }`（互斥枚举，默认 Team）；`[party] mode = team|classic`，也认 `传统/团队/0/1`；`SetMode` 立刻写回 config.ini（只改 `mode` 这一行，注释/人数原样保留） |
| `src\Core\PartyModeSwitch.cs` | 右下角小按钮（画在「切换队员」上方）：两行文字 + tooltip 说明两种模式的差别 + 当前 dll 版本；点了切模式并**当场生效**（清投影 / 重建药水栏） |
| `src\Core\PartyRuntimePoller.cs` | 每拍 `PartyModeSwitch.Update()`；投影注释改成团队模式 |
| `src\Ui\PartyHandProjection.cs` | 重写：① 挂在 `NPlayerHand` 下（坐标与 `HandPosHelper` 同一套空间），② 每张牌是原版 `NHandCardHolder`（自带 hitbox / 悬停 / 可打出高光），③ 点牌 → `Reparent(hand)` + `BeginDrag()` + 原版 `NMouseCardPlay`，④ 位置 = 手牌最上一张牌顶边 − 空隙，按行数自适应缩放并夹进屏幕 |
| `src\Patches\Combat\ProjectedCardHandRemoveGuardPatch.cs` | `NPlayerHand.Remove` 守卫：手上没有原版 holder 的牌（=只有投影）跳过移除，避免上面那个异常 |
| `src\Ui\SharedPotionBelt.cs` | 共享药水栏：槽位总数 = Σ `MaxPotionCount`，按各人偏移摆药水，订阅 5 个玩家事件做实时增删，切人**不重排** |
| `src\Patches\Choice\SharedPotionBeltPatches.cs` | 接管 `NPotionContainer.Initialize`（传统模式原样放行）+ `PotionCmd.TryToProcure` 拾取路由（原定的人满了就交给队里还有空位的人） |
| `src\Ui\PassiveUiRebinder.cs` | 团队模式下药水栏走共享绑定（切人不重建）；新增 `RebindPotionsNow`（切模式立刻重建） |
| `install.ps1` / `tools\selfcheck.ps1` | 安装**保留玩家已有的 config.ini**（模式按钮会往里写 mode，重装不该冲掉）；自检对应改成"config.ini 除外" |

投影位置为什么这么算（而不是继续用屏幕坐标猜）：投影条是 `NPlayerHand` 的子节点，本地坐标系就是
`HandPosHelper.GetPosition(n, i)` 那套 —— 于是"手牌顶边"= `min(槽位 y) − Hitbox高×手牌缩放/2`，
与真手牌永远对齐；行数多时按"可用高度 / 行数"等比缩到 0.14~0.34，横向按视口宽夹 32px。

#### 验证

```
build.ps1                        → 0 个错误
                                   dll sha256 = B2C9BED95A4A63524FE2E568B597D176A5706F4BD0F1CEB607EE08D876049516
verify-changes.ps1               → PASS=70 FAIL=0 exit=0
反向对照 -Dll 上游v0.7.6           → FAIL=67 exit=1
install.ps1 -Apply               → dll 哈希一致: True（config.ini 保留玩家设置）
selfcheck.ps1                    → 全 PASS，checked=127 missing=0
```

新增/改写的断言（都在**编出来的 dll** 上验）：投影是 holder + `UpdateCard` + `HolderMouseClicked` + 无鼠标穿透；
位置用 `HandPosHelper` 算 + `FitScale` 自适应 + `IsEqualApprox` 才写；模式枚举顺序、`mode` 落盘、按钮位置 -74f、
`Apply` 立刻生效；`Sync` 传统模式直接 `Reset`；`OnCardPressed` 用 `NMouseCardPlay` 且**不含** `SwitchTo`/`PlayCardAction`；
共享栏 `TotalSlots` 求和 + 5 个事件 + `EnsureBound` 切人不重排 + 拾取路由；另加一条
「`ParseMode` 不许碰 `ModEntry`」（一旦打日志，selfcheck 的反射解析会因为加载不到 sts2.dll 而失败）。

#### 07:04 补充：团队模式的真实形态（用户原话）

> 「团队模式你可以理解为把所有的人手牌聚集在一起，然后结束回合就是结束所有人的回合；
> 最底下为 P1 角色的卡牌，上面一层在 P1 卡牌后方就是 P2 角色的卡牌，以此类推」

两个追问的答复：① 「最底下」= **当前操控者**（也就是原版那叠大牌手牌），其他队员按槽位往上叠；
② 一次结束全队，**并且取消团队模式下的自动换人**。据此改了两处：

| 改动 | 做法 | 为什么这么做 |
|---|---|---|
| 投影改成**堆叠** | 层间距 `RowStepFraction = 0.45` 个牌高（不再是"行高 + 间距"），`strip.Root.ZIndex = 行数 − i` 让下层压住上层；缩放按"堆叠总高 = 牌高 ×(1+0.45×(层数−1))"来算 | 用户要的是"上层在 P1 卡牌**后方**"，即被下层遮挡；ZIndex 是 Godot 里唯一可靠的层序手段（子节点顺序会被其他代码改动） |
| 拖拽中的那张置顶 | `holder.ZIndex = 40`（投影条最高只到层数） | 否则从条子里拖出来的牌会被自己的条子盖住 |
| 结束回合 = 全队 | Postfix `PlayerCmd.EndTurn`：本机这个人先按原版结束，再对每个"还活着且还没结束"的队员各调一次；`_fanningOut` 防递归 | 挂模型层而不是按钮：按钮/长按/手柄/`EndPlayerTurnAction` 最后都走 `PlayerCmd.EndTurn`，且它自带幂等；原版的 `PlayersReadyToEndTurn`、`PlayerEndedTurn`、`EndTurnSignalSource` 全部照常工作 |
| 团队模式不自动换人 | `OnPlayerEndedTurn` 一进来就按 `Mode == Team` 返回 | 全队都结束了，没有"下一位"可交接；留着只会去找一个不存在的人 |
| 投影在禁用期收起 | `Sync` 与 `OnCardPressed` 都判 `CombatManager.PlayerActionsDisabled` | 敌人回合/结算期间原版手牌是灰的、点不动；投影如果不收，牌面仍显示"可打出"高光并被点中，会往队列里塞一张 phase 不对的牌 |

补充一处判断题（写在这里免得下次重新推）：**结束回合没有"撤销"窗口**。
最后一位队员 `SetReadyToEndTurn` 时原版就 `TrySetResult` 推进敌人回合，按钮同时被禁用，
所以团队模式下不需要把"撤销结束回合"也展开给全队 —— 那段代码一旦加上就是永远不会执行的死代码。

验证（这一轮）：`build.ps1` 0 错误；`verify-changes.ps1` **70 项全 PASS**；反向对照 **67 项 FAIL**；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` checked=127 missing=0 全 PASS。
dll sha256 = `B2C9BED95A4A63524FE2E568B597D176A5706F4BD0F1CEB607EE08D876049516`（v0.25.0）。

#### 未验证（诚实清单）

1. **观感**：投影行与手牌的实际间距、缩放比例、五行时会不会压到顶栏 —— 只能进游戏看；
   日志里有 `Hand projection: N row(s), card scale S, band y a … b (hand top c, card WxH)` 可对账。
2. **点击手感**：投影牌点下去后卡面会跳到"被拿起"尺寸跟手（`BeginDrag` 的 `HoverScale`），
   与真手牌一致但与投影的小尺寸有落差；若用户觉得跳，可改成按投影缩放拖拽。
3. **投放上限**：一个回合里可以连续打任何队员的牌（这是"团队模式"的本意），能量各自扣；
   若出现"打完 A 的牌后 B 的牌打不出"这类现象，查 `PlayerCombatState.Energy` 与 `ActionQueue` 状态。
4. 共享药水栏的顺序 = `runState.Players` 顺序（队长在前），不是按拾取时间；
   某人槽位上限被遗物改变时整条重排（绿槽数量会跳一下）。
5. `GrowPotionHolders` 只增不减：上限降低时多出来的绿槽会留在末尾，直到重开一局。

### 14x) 07:16 封存 v0.25.0、回滚到 v0.24.4 基线、删掉三处死代码

用户原话：「回滚06:30那个版本,删除死代码,目前这个封存这个版本的zip格式,后续补充用」。

三件事都做了，顺序是**先封存再回滚**（没有 git，先动手就再也拿不回来了）：

1. **封存**：`archive\LocalPartyPlus-v0.25.0-team-mode.zip`（85 个文件，3.19 MB）——
   源码 + 脚本 + 文档 + `dist\` 产物都在里面；排除 `_decompile`（31 MB，可重新反编译）与 `.godot`/`obj`/`bin`。
   注：第一次用 `Compress-Archive -Path <一堆文件>` 直接把目录层级压平了（85 条全在根、`config.ini` 重复），
   改成 `robocopy` 到临时目录 + `ZipFile::CreateFromDirectory` 才对。
2. **回滚**：按 06:30（v0.24.4）的源码逐个还原
   —— 5 个 0.25 新文件删除；`PartyConfig` / `PartyHandProjection` 整份写回原版；
   `PartyRuntimePoller` / `PassiveUiRebinder` / `PartyController` / `ModEntry` 各回退一两处；
   `csproj`+manifest 退回 0.24.4；`mod\config.ini` 去掉 `mode` 行；`install.ps1` / `selfcheck.ps1` / `verify-changes.ps1`
   也一并退回（断言从 70 项回到 64 项 —— 留着 0.25 的断言在回滚后必然全红）。
3. **删死代码**（3 处，全工程零引用）：
   - `src\Ui\NPartyBuilderScreen.cs.removed-20261129`、`src\Ui\NSoloPartySubmenu.cs.removed-20261129`
     —— 11-29 改名停用的旧自绘界面，扩展名不是 `.cs`，`csproj` 的 `src\**\*.cs` 从来没编过它们；
   - `PartyConfig.MinPartySize` / `MaxPartySize` —— `Load` 里用的是字面量 2/6；
   - `PartyController.SlotOf(Player)` —— 切人走的是 `ActiveSlot`/`CurrentPlayers` 另一条路。
   做法：先用两条脚本扫「声明了但全工程只出现一次」的方法/字段，再逐个确认不是 Harmony 目标、
   不是 Godot 生命周期回调（`_Ready`/`_Process`/`Prefix`/`Postfix` 这些**按名字**被调用的绝不动）。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` **64 项全 PASS**；反向对照 **61 项 FAIL**；
`install.ps1 -Apply` 哈希一致；`selfcheck.ps1` checked=122 missing=0、6/6 文件一致。
dll sha256 = `F2354A5CA00BC8B4E3BFC19BE22AD32587DD6BDF355260223FDA9D651F938977`
（06:30 那版是 `6DCC628F…`，删死代码后重编所以变了，行为等价）。
当前主工程的还原点另存为 `archive\LocalPartyPlus-v0.24.4-baseline.zip`。

### 参考实现调研

`docs\REF-TEAMMATE-VIEW.md`：右键队友头像观战（SpectateMate，工坊 3832499210）与显示队友手牌
（ShowPlayerHandCards，工坊 3747606660）两个模组的真实做法。要点：
**切人零抖动靠"换绑定不换节点"**（`NEnergyCounter._player` + 重挂 `EnergyChanged`、
`NCombatCardPile._pile` + 重挂 `CardAddFinished/CardRemoveFinished`、遗物药水 `ContainerClear + Initialize`），
**队友手牌靠 mini `NCard` 挂在 `NMultiplayerPlayerState` 下 + 订阅 `CardPile.ContentsChanged`**。
这两条是下一轮改「切人抽搐」和「看队友手牌」的依据。

### 14y) 07:47 两个模组改名（全新身份）+ 恐惧模式选人适配 + 打包发布

用户 07:16：「帮我把还不够难模组里面改名为:这足够难了!，源码一样改相关；然后这个改名:单人操控多名角色，
源码也要改相关，开始界面的那个"单人小队模式"一样改；格式与作者等可以照抄还不够难，我们算原创，记得写 md，
我打算发 github；2 份源码整理好发到下载，然后给维护作品集发信，让它负责将源码整理到作品集、发 github、发 steam 创意工坊」
＋附加：「记得适配恐惧模式，单人操控多名角色在恐惧模式选人界面不能切换玩家」。
追问后拍板：**连内部标识一起换（全新身份）**、作者名照抄还不够难 md 里写的（= `Coll-ed`）、
英文副标题 `(Too Much Difficulty)` / `(One Person, Many Characters)`、源码包放 `C:\Users\34294\Downloads`。

**改名（全新身份，不是只改显示名）**

| | 旧 | 新 |
|---|---|---|
| 本模组 | id `LocalParty` / 「单人控制多角色」 | id `OnePersonManyCharacters` / 「单人操控多名角色 (One Person, Many Characters)」 |
| 难度模组 | id `NotEnoughDifficulty` /「还不够难！(Not Enough Difficulty)」· bwnotfound | id `TooMuchDifficulty` /「这足够难了！(Too Much Difficulty)」· Coll-ed |

- 本模组：程序集名 / 根命名空间 / `ModEntry.ModId` / Harmony id / 日志标签 / `user://` 文件名 /
  主菜单按钮节点名（`OPMCButton`）/ 本地化 key（`ONEPERSONMANYCHARACTERS-SOLO_PARTY`）全部跟着换；
  类名保留 `LocalParty*` 前缀（内部标识，跟着改只增加 churn 风险）。
- 难度模组：68 个 .cs 整份 token 替换（`NotEnoughDifficulty`→`TooMuchDifficulty`，含命名空间与
  `NotEnoughDifficultyConfig`）、本地化 key 前缀（`TOOMUCHDIFFICULTY-*`）、目录 / 文件 / 工程名 / csproj /
  project.godot、设置面板标题（还不够难 → 这足够难了）。
- **pck 是程序化重生成的**：按 pck 格式（GDPC / packFormat 3）把 vendor 的 `LocalParty.pck` 解出 4 个条目
  （2 个本地化 json + `mod_image.png.import` + ctex），改路径前缀后用 `tools\MakePck out.pck <id> <srcDir>` 重打；
  MakePck 把文件挂在 `<id>/` 下，所以图标 `.import` 里的 `path`/`dest_files` 也要指到
  `<id>/.godot/imported/…`（否则图标读不到）。
  踩坑：`Compress-Archive -Path <一堆文件>` 会把目录压平（85 条全在根、同名文件重复）——
  正确做法是 robocopy 到临时目录再 `ZipFile::CreateFromDirectory`。

**恐惧模式（Dread）选人界面适配**（用户附加项）

根因：`NDreadScreen` 是标准选人界面的**复制品**（`IStartRunLobbyListener`、同一套
`CharSelectButtons/ButtonContainer` 布局、同样的私有字段名），但我们的补丁全挂在
`NCharacterSelectScreen` 上 —— Dread 里点角色卡只改本机、点完准备网格还被禁用，
表现就是"切不了玩家"。做法：新增 `PartyCharSelect`（按 **Node + 反射**取 `_charButtonContainer`
等字段）与 `PartyCharacterAssign`（指派 / 恢复本机 / 图标同步 / 重排的共用实现），
标准屏幕与 `NDreadScreen` 各挂一份薄补丁（`SelectCharacter` / `OnSubmenuOpened` / `OnEmbarkPressed`），
并在 Dread 的 `OnSubmenuOpened` 里用 `_lobby` 兜底绑定房间。
✅ **2026-11-30 08:00 用户实机验证：Dread 选人界面加人 / 指派 / 切换编辑对象均正常。**

**发布**

- 源码包：`C:\Users\34294\Downloads\OnePersonManyCharacters-1.0.0-source.zip`（83 文件 / 4.5 MB）、
  `TooMuchDifficulty-1.0.0-source.zip`（431 文件 / 3.5 MB），都含 `dist` 产物与 README。
- 已给「维护作品集」会话（`session-39f6ceab…`）发信派活：进作品集 / 发 GitHub / 发创意工坊。
  注意信箱的 `kind:"request"` 只收四种系统动作（archive-subagents / prune-session / disable-plugin /
  edit-config），**派活要用 `kind:"info"` + `priority:"urgent"`**，否则 400。
- 上游署名保留（NED README 写着「上游设计与实现归 bwnotfound，本分支受委托移植」；本模组上游
  LocalParty v0.7.6 MIT）—— 要改成"纯原创"口径得用户明确说，我不擅自删。

验证：`build.ps1 -Clean` 0 错误；`verify-changes.ps1` 64 项全 PASS；反向对照 61 FAIL；
`install.ps1 -Apply` 哈希一致（装到 `mods\OnePersonManyCharacters\`，旧 `mods\LocalParty\` 已删）；
`selfcheck.ps1` 全 PASS（checked=118 missing=0）；难度模组 `dotnet build` 0 错误、已装到 `mods\TooMuchDifficulty\`。

## 许可与本地样本

本工程代码为 MIT（`LICENSE`，© 2026 Coll-ed）。
`vendor\LocalParty-v0.7.6\` 只是**本地校验用的旧构建样本**（`verify-changes.ps1` 拿它做反向对照，
证明断言不是空转），**不随发布包分发**，也不出现在 README 里。

## §14z · 2026-11-30 08:0x：去掉上游口径（用户明确要求）+ Dread 实机确认

用户原话（逐字）：

> 单人全体不用上游,里面大部分内容已经属于自己的原创了,这里删掉,原创口吻,不用发信了
> 单人控制多人恐惧模式验证为成功 …

**做了三件事**

1. `README.md`：删掉「上游：vendor 里的 LocalParty v0.7.6…由它反编译重编而来」那一行，
   改成作者 / 许可；「与工坊版同 id 冲突」改成"不要和本模组的旧 id 版本同时装"（不点名上游）；
   `selfcheck` 说明里的"对上游 dll 的反向对照"改成"对 `vendor\` 里旧构建样本的反向对照（不进发布包）"；
   末节「许可」改成"MIT，见 LICENSE；vendor 只是本地样本"。
2. 新增 `LICENSE`（MIT，© 2026 Coll-ed）。
3. `docs\ENV-SNAPSHOT-2026-11-30.md` 改成新身份（id / 版本 1.0.0 / dll 路径与哈希 / 安装目录 /
   Dread 已验证），`tools\selfcheck.ps1` 里那条 `"LocalParty.dll @ net9.0"` 的过期提示语顺手改成新名字。

**没做的**（避免越界）：没有删 `vendor\` 目录本体 —— 反向对照（61 FAIL）靠它证明断言不是空转；
但它不进发布包。另：这等于把"移植/委托"的表述从对外文档里去掉了，**代码与上游的历史关系仍在**
（内部 NOTES 与 git 之外的事实不会因为改 README 而消失），后续若要严格合规，建议保留一份内部溯源记录。

**Dread 状态**：用户实机确认"单人操控多名角色"在恐惧模式选人界面切换玩家成功 —— §14y 里那条
"⚠️ 未实机验证"已就地改成 ✅。

## §14aa · 2026-11-30 08:3x：日志改成 JSON 开关（默认关）

用户口径：「关于日志那些自己做一个 json 配置文件，默认关闭日志，防污染玩家数据」。

**做了什么**

| 项 | 内容 |
|---|---|
| 新文件 | `src\Core\PartySettings.cs`：读/生成 `mods\OnePersonManyCharacters\settings.json`（`{"log": false}` + 一行 `_说明`）。文件不存在时启动自动写一份默认的；JSON 坏了回落默认值并留一行 Error |
| 新文件 | `src\Core\ModLog.cs`：本模组唯一的日志出口。`Info`/`Warn` **只在 `log=true` 时输出**；`Error` **始终输出**（真故障，量极小，玩家反馈需要） |
| 调用点 | 24 个文件、129 处 `ModEntry.Logger.*` / `Logger.*` 全部换成 `ModLog.*`（脚本批量替换后 grep 复核：除 `ModLog` / `PartySettings` 外无残留） |
| 入口 | `ModEntry.Initialize`：先 `PartySettings.Load`，再 `ModLog.Enabled = Settings.Log`；`Loaded ...` 那行也走 `ModLog.Info`（默认静默） |

**为什么保留 Error**：全静默会让"补丁没挂上 / 配置读坏"这类问题对玩家完全不可见；
这类日志一轮只有 0~3 行，不会刷屏。

**验证**：`build.ps1 -Clean` 0 错误（dll 152,576 B / sha256 `1265029A…`）；
`verify-changes.ps1` 64 项全 PASS；反向对照 61 FAIL；`install.ps1 -Apply` 6 文件哈希一致；
`selfcheck.ps1` 全 PASS（checked=118 missing=0）。**未实机**：settings.json 的自动生成与 `log=true` 的开启效果要跑一次游戏确认。

## §14ab · 2026-12-02 19:2x：奖励「双双跳过卡牌」后卡住 / 奖励跑到新房间结算

用户口径：「2 个人击败敌人双双跳过拿取卡牌后，因为没有触发自动化流程导致进入下一个房间转到另外一名玩家是卡住
——仍然触发了自动化，导致另外一位玩家的卡牌奖励结算没有在原房间结束而在新房间结算出现 bug」。

**日志证据**（`%APPDATA%\SlayTheSpire2\logs\godot.log`，v1.0.0，19:0x 那一局）

| 行 | 内容 | 说明 |
|---|---|---|
| 64666 / 64667 | `Beginning rewards set Id: 1 Owner: 1` / `Owner: 2`，都是 `GoldReward,CardReward` | 两人各一份 |
| 64678 / 64696 | `Sending player choice id N … result PlayerChoiceResult indexes 3` | 两人都在卡牌界面选了第 0 个 alternative（跳过），不是选中卡 |
| 64682 | `Screen: closed the map that belonged to another member before handing control to 1` | 切人时 P2 的地图开着 → 说明 `Proceed()` 已经跑过 |
| 64722-64723 | `Skipping remaining rewards for local player 1 … completed with state: Skipped` | **P1 的 set 到退房都没完成**（跳过卡牌不置 `SuccessfullySelected`） |
| 64751 / 64755 | `P2 还有奖励没领 / rewards left` | 进入事件房后仍在提示 P2 有待领奖励 |
| 64763 | `Rewards: showing rewards for member 2 (2 entries, terminal=True)` | **在事件房里弹出了上一场战斗的奖励界面** —— 用户看到的那个 bug |

同类残留还有 61749/61750（`local player 2` 退房才 Skip P2 的 set）与 70212/70213。

**根因（两条，互相独立）**

1. **判据错**：`PendingSetFor` 用 `RewardsSet.AllRewardsSuccessfullySelected` 推"他还欠一次继续"。
   玩家在卡牌界面点「跳过」时 `CardReward.OnSelect` 返回 `false`，`Reward.SelectUnsynchronized` 只在成功领取时置
   `SuccessfullySelected`，所以那份 set **永远** `AllRewardsSuccessfullySelected == false`。
   两人各跳一张牌 → 互相认为对方还有奖励 → 按一次「继续」来回切一次，退不了房。
2. **清不干净**：`RewardsSetSynchronizer.BeforeLeavingRoom` 只处理 `LocalPlayer` 那一份
   （`GetRewardStateForPlayer(LocalPlayer)`）。单进程里 `LocalContext.NetId` 会随切人变，退房时只结算当时那一位，
   其他人的 set 一直挂在栈上：`RewardsSet.Offer` 的 `await task` 永不完成，切人时又被 `ShowPendingFor` 当成"待领"
   弹出来 —— 奖励就跑到下一个房间结算了。

**改法**

| 位置 | 改动 |
|---|---|
| `Party\PartyRewardsFlow.cs` | 新增 `ConfirmedSets`（`ConditionalWeakTable<RewardsSet,object>`）+ `MarkConfirmed`/`IsConfirmed`：**"谁按过「继续」就记谁"**，作为"他还欠不欠继续"的唯一判据；`PendingSetFor` = 栈顶未完成 **且未确认**；新增 `StackedSetFor`（只取栈顶，不再用 `AllRewardsSuccessfullySelected`）；`TryAdvanceToNextMember` 一进来就标记当前玩家，放行前调 `CloseSets` |
| 同上 | 新增 `CloseSets(reason, includeUnconfirmed, skipCurrentPlayer)`：反射调原版 private `SkipRewardsSetOnStackTopForPlayer(Player)`，把**每位队员**栈上残留的 set 走原版的 Skip → Complete 路径结算掉（释放 `completionSource`）；`includeUnconfirmed` 区分"全员已确认"与"真要离开房间"；`skipCurrentPlayer` 让退房时本地那位仍由原版处理（保留 `RewardSetSkippedMessage` 与 `RewardsSkippedDuringRoomExit`） |
| 同上 | `ShowPendingFor` 加房间校验：`set.Room` 与 `RunState.CurrentRoom` 不是同一个对象就不弹（跨房间弹旧界面是用户看到的现象） |
| `Patches\Rewards\PartyRewardsRoomExitPatch.cs`（新） | `RewardsSetSynchronizer.BeforeLeavingRoom` 的 prefix：`CloseSets("leaving the room", includeUnconfirmed: true, skipCurrentPlayer: true)` |
| `Party\PartyActChangeFlow.cs` | 升幕的「继续」也 `MarkConfirmed`；全员确认后 `CloseSets("act change confirmed", false)` |

**为什么不用"跳过"记账**：`CancelForeignCardReward` 在切人时会给正在选的那张牌 `SetResult(null)`，
它同样会让那张 reward 变成"没领到"；如果按"跳过"记账，玩家被切走一次就丢掉一次拿牌机会。
按"按过继续"记账则不会 —— 被切走的 set 没确认，切回来还能补选。

**验证**
- `dotnet build` 0 error（dll 155,648 B）；`tools\verify-changes.ps1` **全部通过**（新断言：判据不得回退到
  `AllRewardsSuccessfullySelected`、必须存在 `ConfirmedSets`/`IsConfirmed`、必须有 `PartyRewardsRoomExitPatch` 与
  `CloseSets` 调 `SkipTopMethod`）；`tools\verify-targets.ps1` checked=121 missing=0；`install.ps1 -Apply` 哈希一致。
- **未实机**：这轮改动要重开游戏才加载 dll。复现路径：2 人 → 打赢一场普通战斗 → **两人都在卡牌界面点跳过** →
  各按一次「继续」→ 应正常开地图、进下一间房且不再弹出旧奖励界面。


