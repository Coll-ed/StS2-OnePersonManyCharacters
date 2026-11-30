# 0.114 适配记录（LocalParty v0.7.6 → LocalPartyPlus）

游戏版本：`sts2 v0.114.0`（`release_info.json`: commit `a7b9a9c0`）。
上游：LocalParty v0.7.6（MIT），二进制发布，最后一次跟版 0.107.1–0.109.0。

下面分三类记：**API 漂移**（编译期能抓到）、**编译器看不见的签名变化**（返回值类型变）、**反编译产物**（不改就编不过或语义错）。

---

## 一、API 漂移（编译期报错 → 按 0.114 真实签名改）

### 1. `ActChangeSynchronizer.OnPlayerReady(Player)` → `(Player, int actIndex)`

- 0.114 源码：`OnPlayerReady(Player player, int actIndex)`，内部按 `actIndex` 与 `_runState.CurrentActIndex` 比较决定是否推进幕。
- 改法（`src\Patches\Map\LeaderOnlyActChangePatch.cs`）：`__instance.OnPlayerReady(player2, runState.CurrentActIndex)`。
- 依据：原版 `SetLocalPlayerReady()` 里就是 `new VoteToMoveToNextActAction(me, _runState.CurrentActIndex)`——队长代全队确认时用的必须是同一个 index，否则会被判成"旧幕"忽略。
- 这处直接对应玩家反馈的**进二层异常**。

### 2. `MerchantRoom.Inventories` 属性被删

- 0.114：`MerchantRoom` 不再持有库存列表；改为 `RunManager.Instance.MerchantSynchronizer.GetInventoryFor(player)`（`GetLocalInventory()` 只是 `GetInventoryFor(LocalContext.GetMe(...))` 的壳）。
- 改法（`src\Ui\MerchantUiRebinder.cs`）：删掉 `playerSlotIndex >= val.Inventories.Count` 的上界检查，`val3 = MerchantSynchronizer.GetInventoryFor(player)`；拿不到就 return。
- 这处对应"控制 UI / 商店界面"不对的问题。

### 3. `NGame.StartNewSingleplayerRun(CharacterModel, …)` → `(Player, bool, …, bool isCustomGame, int ascensionLevel, DateTimeOffset?)`

- 0.114 签名：
  `StartNewSingleplayerRun(Player player, bool shouldSave, IReadOnlyList<ActModel> acts, IReadOnlyList<ModifierModel> modifiers, string seed, GameMode gameMode, bool isCustomGame, int ascensionLevel = 0, DateTimeOffset? dailyTime = null)`
- 0.111 之前首参是 `CharacterModel`，由游戏内部造 Player；现在必须调用方自己造。
- 改法（`src\Ui\NSoloPartySubmenu.cs`）：
  ```csharp
  Player leader = Player.CreateForNewRun(party[0], unlockState, LocalContext.NetId ?? 1uL);
  await game.StartNewSingleplayerRun(leader, shouldSave: true, acts, Array.Empty<ModifierModel>(),
                                     seed, GameMode.Standard, isCustomGame: false, _ascensionLevel);
  ```
  其余队员仍由 `ExpandSinglePlayerRunPatch`（prefix on `RunState.CreateForNewRun`）补出来——0.114 的 `StartNewSingleplayerRun` 内部也是先 `RunState.CreateForNewRun(单元素列表…)`，拦截点没变。
- netId 约定沿用模组自己的：队长 = 当前本地 id（缺省 1），后续队员 `list.Count + 1` → 2,3,4…
- `(GameMode)1` 就是 `GameMode.Standard`（枚举 `None, Standard, Daily, Dread, Blitz`），改成具名写法。

### 4. `TreasureRoomRelicSynchronizer.OnPicked(Player, int?)` → `(Player, int?, int roundIndex)`

- 0.114 语义：`roundIndex < _currentRound` → **丢弃并告警**；`> _currentRound` → 缓冲；`== ` 才计入本轮投票，全员投完就 `AwardRelics()` 且 `_currentRound++`。
- 模组的玩法是"每个本地球员依次各选一件"，在一次 `_currentRound` 内把 N 个投票逐个灌进去，因此必须传同步器当前的轮次，不能自己数。
- 改法（`src\Party\LocalPartyTreasureCoordinator.cs`）：`AccessTools.Field(typeof(TreasureRoomRelicSynchronizer), "_currentRound")` 读实际值，读不到就告警并退回 0。
- 顺带：`PlayerVote` 是 `TreasureRoomRelicSynchronizer` 的嵌套类型，反编译输出里裸名，已改成限定名。

### 5. `RunState.CreateForNewRun` 首参类型

- 0.114：`CreateForNewRun(IReadOnlyList<Player> players, …)` 保持不变（`<>z__ReadOnlySingleElementList<Player>` 也是 `IReadOnlyList<Player>`），模组的 `ref IReadOnlyList<Player> players` prefix 依旧成立，无需改动。

---

## 二、编译器看不见的签名变化（同名同参数个数，只有返回值变了）

这类**编译一定通过**，但 `CompatScan` 会报（它按完整签名匹配）；语义上要注意：

| 成员 | 0.111 | 0.114 | 影响 |
|---|---|---|---|
| `MerchantInventory.get_AllEntries()` | `IEnumerable<MerchantEntry>` | `List<MerchantEntry>` | 无（`foreach` 照用） |
| `RunManager.OnEnded(bool)` | `SerializableRun` | `PostRunProgressUpdateResult` | 无（`LocalPartyAbandonPatch` 里返回值本来就被丢弃） |

---

## 三、反编译 / 反编译器产物（不改就编不过）

| # | 现象 | 处理 |
|---|---|---|
| 1 | `((Callable)(ref val)).CallDeferred(Array.Empty<Variant>())` ×5 —— C# 不允许对 `ref` 表达式转型 | 改 `val.CallDeferred()`（`Callable.CallDeferred(params Variant[])`） |
| 2 | `StringName.op_Implicit(x)` / `NodePath.op_Implicit(x)` / `Variant.op_Implicit(x)` ×77 —— 显式调用隐式转换运算符非法 | `StringName`/`NodePath` 直接给原参数（隐式转换生效）；`Variant` 改 `Variant.From(x)` |
| 3 | `SignalName.X` 裸名 → 与 `Godot.Control.SignalName` / `Godot.GodotObject.SignalName` 二义 | 按原 DLL 的 IL 逐个限定：`CanvasItem.SignalName.VisibilityChanged`、`NClickableControl.SignalName.Released|Focused|Unfocused`、`SceneTree.SignalName.ProcessFrame` |
| 4 | `ProcessModeEnum` / `InternalMode` / `MouseFilterEnum` / `FocusModeEnum` / `LayoutPreset` / `ScrollMode` / `AutowrapMode` / `ExpandModeEnum` / `StretchModeEnum` / `GenEditState` / `ItemSelectedEventHandler` 裸名 | 它们都是 Godot 的**嵌套类型**；`src\Compat\GlobalUsings.cs` 用 `global using static Godot.{Control,GodotObject,Node,OptionButton,PackedScene,ScrollContainer,TextServer,TextureRect}` 复原 |
| 5 | `Timer` 与 `System.Threading.Timer` 二义；`Environment` 与 `Godot.Environment` 二义 | 前者 `using Timer = Godot.Timer;`；后者写 `System.Environment.NewLine` |
| 6 | `NSoloPartySubmenu` 少 `partial`（GD0001） | 声明改 `public partial class` |
| 7 | `((NSubmenu)this).ConnectSignals()` —— 通过基类限定符访问 protected 成员非法 | 改 `ConnectSignals()` |
| 8 | `_003C_003EO` 缓存委托的内部类 + `_003F val2 = val - 4194332` 的 switch 跳转网（F1–F6/Tab 键映射） | 按 IL 里的真实常量还原：`Key.F1..F6` 取值 `(int)(val - Key.F1)`，`Key.Tab`（=4194306）循环切人 |
| 9 | `RuntimeHelpers.InitializeArray(array, (RuntimeFieldHandle)/*OpCode not supported*/)`（`WatchedKeys`） | 直接写 `new Key[7] { Key.F1, …, Key.F6, Key.Tab }` |
| 10 | `//IL_xxxx: Unknown result type` 注释块 | 正则清掉（不携带信息，且会误导读 IL 的人） |

---

## 四、Harmony 重载解析（不会崩，但要知道打到哪个方法上）

`CombatManager.AllPlayersReadyToEndTurn` 在 0.114 有**两个重载**（0.113.1 也一样）：

```
public  bool AllPlayersReadyToEndTurn()
private bool AllPlayersReadyToEndTurn(CombatTurnState turnState)
```

- 真正的回合推进循环调的是**私有带参**那个（`CombatManager.cs` 第 595 / 721 行），无参版只是包装。
- Harmony 2.4.2 的 `AccessTools.Method(type, "Name")` 遇 `AmbiguousMatchException` 会**回退到零参数匹配**
  （反编 `0Harmony.dll` 的 `AccessTools.Method` 可见 try/catch → `GetMethod(name, all, null, Array.Empty<Type>(), modifiers)`），
  所以 `[HarmonyPatch(typeof(CombatManager), "AllPlayersReadyToEndTurn")]` 稳定解析到**无参版**，`PatchAll` 不会抛。
- 影响：`RequireEveryLocalPartyMemberToEndTurnPatch` 只作用在无参 API（UI 侧查询"是否全员结束回合"），
  **不拦截**回合推进。这是上游模组 0.107 时代的既有写法，本轮没有改动它。
- 为什么没顺手补一层：原版推进条件本身就是"所有玩家都已结束回合"（`PlayersReadyToEndTurn.Count == Players.Count`），
  再插一层属于**行为变更**（有卡住回合的风险），不在"修兼容"范围内；要改应单独决定并实机验证。

其余 65 个"按名字找成员"的目标都是唯一匹配；`[HarmonyPatch] + TargetMethod()` 的 4 处（`PotionCmd.TryToProcure`、
`RelicCmd.Obtain`、`EventSynchronizer.ChooseOptionForEvent`、`OneOffSynchronizer.DoTreasureRoomRewards`）
都写死了参数类型，已逐个核对 0.114 签名**命中**。

---

## 五、游戏更新后怎么重查

```powershell
# 1. 换 _refs\game\sts2.dll 为新版（留 .bak），重编：编译器会列出所有签名漂移
pwsh -File .\build.ps1

# 2. 字符串命名的 Harmony 补丁目标 + 反射字段名（编译器管不到）
pwsh -File .\tools\verify-targets.ps1

# 3. 完整签名级断链（等价于旧的 ModFixer 扫描）
...\还不够难\tools\CompatScan\bin\Debug\net9.0\CompatScan.exe .\dist\LocalParty.dll ..\_refs\game\sts2.dll

# 4. 需要新 API 细节时刷新元数据快照
#    注意带上游戏目录：否则 Steamworks.NET 解析不到，RunManager 这类类型只会写一行 ERROR，成员全缺
...\还不够难\tools\DumpApi\bin\Debug\net9.0\DumpApi.exe ..\_refs\game\sts2.dll .\_decompile\sts2-api.txt `
    "..\_refs\game;D:\Steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64"
#    或一把梭：pwsh -File .\tools\decompile-refs.ps1 [-Full]
```

顺序别反：**先编译**（能抓到"参数变了"），再 `verify-targets`（能抓到"私有成员改名"），最后 `CompatScan`（能抓到"返回值变了"）。三者互不覆盖。
