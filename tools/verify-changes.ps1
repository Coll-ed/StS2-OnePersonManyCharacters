# 证明 PartyController 这一轮的三处改动真的在**编出来的 dll** 里（不是只在源码里）
#
#   pwsh -File tools\verify-changes.ps1
#
# 做法：把 dist\OnePersonManyCharacters\OnePersonManyCharacters.dll 反编译成 C#，逐个方法切出来断言结构。
# 说明：运行时行为（回合开始是否真的不拉回队长）需要进游戏看，静态只能证明"发出去的二进制里是这套逻辑"。
param(
    [string]$Root = (Split-Path $PSScriptRoot -Parent),
    [string]$Dll = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\OnePersonManyCharacters\OnePersonManyCharacters.dll')
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Dll)) { throw "找不到产物: $Dll（先跑 build.ps1）" }

$fails = 0
function Check([string]$name, [scriptblock]$body) {
    try { $r = & $body; Write-Output ("  PASS  {0,-46} {1}" -f $name, $r) }
    catch { $script:fails++; Write-Output ("  FAIL  {0,-46} {1}" -f $name, $_.Exception.Message) }
}

# ---- 反编译整个 dll（一次），再按方法名切块 ----
$lines = & ilspycmd $Dll 2>$null
if (-not $lines -or ($lines | Measure-Object).Count -lt 100) {
    throw "反编译失败（只拿到 $($lines | Measure-Object | Select-Object -ExpandProperty Count) 行）——检查 ilspycmd 是否可用"
}
$text = ($lines -join "`n")

function Get-MethodBody([string]$method) {
    # $method 可以是方法名（自动补 '('），也可以是完整签名片段（自带 '(' 就原样找）
    $needle = if ($method.Contains('(')) { $method } else { $method + "(" }
    $idx = $text.IndexOf($needle)
    if ($idx -lt 0) { throw "反编译结果里找不到 $method" }
    $start = $text.LastIndexOf("`n", $idx)
    # 从签名所在行开始做花括号配平
    $i = $text.IndexOf("{", $idx)
    if ($i -lt 0) { throw "$method 没找到方法体" }
    $depth = 0; $inStr = $false; $j = $i
    while ($j -lt $text.Length) {
        $c = $text[$j]
        if ($inStr) {
            if ($c -eq '\') { $j += 2; continue }
            if ($c -eq '"') { $inStr = $false }
            $j++; continue
        }
        if ($c -eq '"') { $inStr = $true; $j++; continue }
        if ($c -eq '{') { $depth++ }
        elseif ($c -eq '}') { $depth--; if ($depth -eq 0) { break } }
        $j++
    }
    return $text.Substring($start, $j - $start)
}

function Get-MethodBodyIn([string]$marker, [string]$method) {
    # 先定位到某个类/字段标记，再在它之后找方法体 —— 同名 Postfix 有好几个，直接找会撞上第一个
    $mi = $text.IndexOf($marker)
    if ($mi -lt 0) { throw "反编译结果里找不到 $marker" }
    $needle = if ($method.Contains('(')) { $method } else { $method + "(" }
    $idx = $text.IndexOf($needle, $mi)
    if ($idx -lt 0) { throw "$marker 之后找不到 $method" }
    $start = $text.LastIndexOf("`n", $idx)
    $i = $text.IndexOf("{", $idx)
    if ($i -lt 0) { throw "$method 没找到方法体" }
    $depth = 0; $inStr = $false; $j = $i
    while ($j -lt $text.Length) {
        $c = $text[$j]
        if ($inStr) {
            if ($c -eq '\') { $j += 2; continue }
            if ($c -eq '"') { $inStr = $false }
            $j++; continue
        }
        if ($c -eq '"') { $inStr = $true; $j++; continue }
        if ($c -eq '{') { $depth++ }
        elseif ($c -eq '}') { $depth--; if ($depth -eq 0) { break } }
        $j++
    }
    return $text.Substring($start, $j - $start)
}

Write-Output '=== 产物里的 PartyController 行为 ==='

Check 'OnTurnStarted 先取"当前操控者"，再退回 FirstOrDefault' {
    $b = Get-MethodBody 'public static void OnTurnStarted'
    $getPlayer = $b.IndexOf('GetPlayer')
    $first = $b.IndexOf('FirstOrDefault')
    if ($getPlayer -lt 0) { throw '没有 GetPlayer（说明没保留当前操控者）' }
    if ($first -lt 0) { throw '没有 FirstOrDefault 兜底（队员全死时无法切换）' }
    if ($getPlayer -gt $first) { throw '顺序反了：先 FirstOrDefault 再 GetPlayer = 仍然会拉回队长' }
    if ($b -notmatch 'LocalContext\.NetId') { throw '没有读 LocalContext.NetId' }
    'GetPlayer → (死了才) FirstOrDefault'
}

Check 'CreateParty 的"明确选人"分支不再按 config 自动补人' {
    $b = Get-MethodBody 'public static IReadOnlyList<Player> CreateParty'
    if ($b -match [regex]::Escape('list.Count >= 2')) { throw '仍存在 list.Count >= 2 的旧守卫（会掉进 config 补齐分支）' }
    if ($b -notmatch 'Created selected local party') { throw '缺少打点日志，切错方法体了' }
    # 日志之后必须直接 return，而不是继续往下走 config 补齐
    $logIdx = $b.IndexOf('Created selected local party')
    $retIdx = $b.IndexOf('return list;', $logIdx)
    if ($retIdx -lt 0) { throw '日志之后没有直接 return list' }
    'pending 分支直接返回 list（1 人就是 1 人）'
}

Check 'OnCombatEnded 清掉战斗 UI 缓存' {
    $b = Get-MethodBody 'public static void OnCombatEnded'
    if ($b -notmatch 'CombatUiRebinder\.ResetBinding\(\)') { throw '没有调用 CombatUiRebinder.ResetBinding()' }
    if ($b -match '_shownCombatHint') { throw 'OnCombatEnded 还在复位提示标志 → 每场战斗第一回合都会弹一次开局提示' }
    'CombatUiRebinder.ResetBinding()；开局提示不再每战重弹 ✔'
}

Check 'ResetTransientFlowState 同时清两套缓存' {
    $b = Get-MethodBody 'public static void ResetTransientFlowState'
    if ($b -notmatch 'PassiveUiRebinder\.ResetBinding\(\)') { throw '缺 PassiveUiRebinder.ResetBinding()' }
    if ($b -notmatch 'CombatUiRebinder\.ResetBinding\(\)') { throw '缺 CombatUiRebinder.ResetBinding()' }
    'Passive + Combat 都清'
}

Check '顶栏兜底轮询在（遗物栏跟随的实现）' {
    $p = Get-MethodBody 'private static void Poll'
    if ($p -notmatch 'EnsurePassiveUiFollowsLocalPlayer\(\)') { throw 'Poll 里没有调用 EnsurePassiveUiFollowsLocalPlayer' }
    $e = Get-MethodBody 'private static void EnsurePassiveUiFollowsLocalPlayer'
    if ($e -notmatch 'PassiveUiRebinder\.BoundNetId') { throw '兜底逻辑没比对 BoundNetId' }
    'Poll → EnsurePassiveUiFollowsLocalPlayer → BoundNetId 比对'
}

Check '入口就是原版多人流程（零自绘界面）' {
    if ($text -match 'class NPartyBuilderScreen') { throw '自绘界面还在产物里' }
    if ($text -match 'class NSoloPartySubmenu') { throw '上游界面还在产物里' }
    if ($text -notmatch 'class LocalPartyVanillaHostPatch') { throw '没有原版 StartHostAsync 的拦截补丁' }
    if ($text -notmatch 'NMultiplayerHostSubmenu') { throw '没引用原版"多人模式选择"界面' }
    if ($text -notmatch 'InitializeMultiplayerAsHost') { throw '没走原版 InitializeMultiplayerAsHost' }
    if ($text -notmatch 'StartENetHost') { throw '没换成 ENet 本地房' }
    '原版五张卡 → 原版房间（ENet 本地房）✔；自绘/上游界面 ✘'
}

Check '放弃时走阵亡演出（ShowGameOverScreen）' {
    $b = Get-MethodBody 'private static async Task AbandonLocalParty'
    if ($b -notmatch 'ShowGameOverScreen') { throw '没有调用 NRun.ShowGameOverScreen' }
    if ($b -notmatch 'hasResult') { throw '没有用 hasResult 区分有无结果' }
    'OnEnded → hasResult ? ShowGameOverScreen : 回主菜单'
}

Check '原版房里「创建/踢人/开局」三处接线都在' {
    if ($text -notmatch 'class LocalPartyInviteButtonPatch') { throw '缺「邀请→创建新角色」补丁' }
    if ($text -notmatch 'AddMember') { throw '没有加人逻辑' }
    if ($text -notmatch 'TryAddPlayerInFirstAvailableSlot') { throw '没复用原版加人方法（自己在造玩家对象）' }
    if ($text -notmatch 'class LocalPartyKickButtonPatch') { throw '缺 ✕ 踢人补丁' }
    if ($text -notmatch 'LocalPartyKick') { throw '没有挂 ✕ 按钮' }
    if ($text -notmatch 'RemoveMember') { throw '没有移除逻辑' }
    if ($text -notmatch 'class LocalPartyStartRunPatch') { throw '缺开局接管补丁' }
    if ($text -notmatch 'ConfigureNextParty') { throw '开局没有把房间里的人交出去' }
    if ($text -notmatch 'StartNewSingleplayerRun') { throw '开局没转成单机扩人' }
    '邀请→加人 / ✕→踢人 / 开局→单机扩人 ✔'
}

Check 'loading 遮罩在 finally 里收掉（退回模式选择不卡死）' {
    $b = Get-MethodBody 'private static async Task StartLocalHostAsync'
    if ($b -notmatch 'StartENetHost') { throw '切错方法体了（不是本地房那一段）' }
    # 必须存在 finally 块，且里面把遮罩置为不可见（反编译会把属性访问包成 ((CanvasItem)x).Visible）
    if ($b -notmatch 'finally\s*\{[^{}]*\)?\.Visible\s*=\s*false\s*;') {
        throw '没有 finally { loadingOverlay.Visible = false; } —— 成功路径会把全屏遮罩留在模式选择界面上'
    }
    'finally { loadingOverlay.Visible = false; } ✔'
}

Check '邀请按钮绑完立刻重算可见性（按钮不再被原版藏掉）' {
    $b = Get-MethodBody 'private static void Postfix(NInvitePlayersButton __instance, StartRunLobby lobby'
    $bind = $b.IndexOf('LocalPartyRoom.Bind(lobby)')
    $show = $b.IndexOf('ForceShow')
    if ($bind -lt 0) { throw 'Initialize 的 postfix 里没有 Bind' }
    if ($show -lt 0) { throw 'Bind 之后没有重算可见性（原版 Initialize 内部那次 UpdateVisibility 早于 Bind）' }
    if ($show -lt $bind) { throw '顺序反了：先显示再绑定，IsActive 还是 false' }
    $f = Get-MethodBody 'internal static void ForceShow(NInvitePlayersButton button'
    if ($f -notmatch '\.Visible\s*=\s*true') { throw 'ForceShow 没有把容器置为可见' }
    'Bind → ForceShow → container.Visible = true ✔'
}

Check '退房时放掉房间引用（不会往已清理的房里加人）' {
    if ($text -notmatch 'class LocalPartyLobbyCleanUpPatch') { throw '缺 StartRunLobby.CleanUp 的清理补丁' }
    $b = Get-MethodBody 'private static void Postfix(StartRunLobby __instance'
    if ($b -notmatch 'LocalPartyRoom\.Reset\(\)') { throw '退房时没有 Reset' }
    'CleanUp → Reset() ✔'
}

Check '加人/踢人都通知 LobbyListener（界面才会刷新）' {
    $c = Get-MethodBody 'private static void RaisePlayerConnected'
    if ($c -notmatch 'LobbyListener') { throw '只发了 PlayerConnected 事件，没走 LobbyListener → 房间界面不会长出新行（点邀请看起来"无反应"）' }
    if ($c -notmatch 'PlayerConnected') { throw 'RaisePlayerConnected 里没有 PlayerConnected 调用' }
    $d = Get-MethodBody 'private static void RaisePlayerDisconnected'
    if ($d -notmatch 'LobbyListener') { throw '踢人只发事件，没走 LobbyListener' }
    if ($d -notmatch 'RemotePlayerDisconnected') { throw '没有调用 RemotePlayerDisconnected' }
    'LobbyListener.PlayerConnected / RemotePlayerDisconnected 都在 ✔'
}

Check '启动日志读程序集版本，不再写死 v0.7.6' {
    $b = Get-MethodBody 'public static void Initialize'
    if ($b -notmatch 'GetName\(\)\.Version') { throw 'Initialize 里没有读程序集版本（仍是写死字符串）' }
    if ($text -match 'v0\.7\.6 bootstrap') { throw '产物里仍存在写死的 "v0.7.6 bootstrap" 字符串' }
    'Assembly.GetName().Version ✔'
}

Check '选人：回退到 2026-11-29 23:42 的基线（写卡后把本机改回）' {
    if ($text -notmatch 'class LocalPartyCharacterAssignPatch') { throw '缺 SelectCharacter 的写入补丁（基线版本）' }
    if ($text -notmatch 'class LocalPartyRowClickPatch') { throw '缺"点成员行切换编辑对象"的补丁' }
    $p = Get-MethodBodyIn 'class PartyCharacterAssign' 'internal static void AfterAssign(Node screen, NCharacterSelectButton charSelectButton)'
    if ($p -notmatch 'GetEditTarget') { throw 'postfix 里没有取编辑对象' }
    # 基线顺序：先写目标，再把本机改回（从"写目标"往后找第一次恢复）
    $assignIdx = $p.IndexOf('ChangeCharacter(lobby, editTarget.Value.id')
    if ($assignIdx -lt 0) { throw '没有写目标玩家' }
    $restoreIdx = $p.IndexOf('ChangeCharacter(lobby, lobby.LocalPlayer.id', $assignIdx)
    if ($restoreIdx -lt 0) { throw '写完之后没有把本机玩家改回去' }
    if ($p -notmatch 'if \(Suppress\)') { throw 'Suppress 分支没处理（程序化选卡会把本机角色改掉）' }
    # 回退后不应再存在本轮加的两处（LocalPlayer 接管 / SetLocalCharacter 改道）
    if ($text -match 'class LocalPartyLocalPlayerPatch') { throw 'LocalPlayer 接管还在（本轮要求回退）' }
    if ($text -match 'class LocalPartySetLocalCharacterPatch') { throw 'SetLocalCharacter 改道还在（本轮要求回退）' }
    '基线：写目标 → 改回本机；LocalPlayer / SetLocalCharacter 两处已回退 ✔'
}

Check '切人后「准备」按钮自动唤回（按新对象状态）' {
    if ($text -notmatch 'RefreshEmbarkState') { throw '没有切人后刷新准备按钮的逻辑' }
    $b = Get-MethodBody 'internal static void RefreshEmbarkState'
    if ($b -notmatch '_embarkButton|EmbarkButton') { throw '没有动原版确认按钮' }
    if ($b -notmatch 'IsReady') { throw '没有按"这名成员是否已准备"决定可点/不可点' }
    if ($b -notmatch 'Disable\(\)') { throw '已准备时没有禁用' }
    if ($b -notmatch 'Enable\(\)') { throw '未准备时没有启用（切回房主就会缺按钮）' }
    $s = Get-MethodBody 'internal static void SetEditTarget'
    if ($s -notmatch 'RefreshEmbarkState') { throw '切换编辑对象时没有刷新准备按钮' }
    'SetEditTarget / 准备后 → RefreshEmbarkState ✔'
}

Check '踢出：✕ 挂在成员行自己身上（不是容器的直接子节点）' {
    if ($text -notmatch 'class LocalPartyKickButtonPatch') { throw '缺踢人补丁' }
    $b = Get-MethodBodyIn 'class LocalPartyKickButtonPatch' 'private static void Postfix(NRemoteLobbyPlayer __instance'
    if ($b -notmatch 'LocalPartyKick') { throw '没有挂 ✕ 按钮' }
    if ($b -notmatch 'RemoveMember') { throw '✕ 没有调用 RemoveMember' }
    if ($b -notmatch 'PlayerId') { throw '没有按 PlayerId 判断是不是自己那行' }
    # 行是 _container.AddChildSafely(...) 的子节点，在容器上遍历直接子节点永远找不到行
    if ($text -match 'class LocalPartyKickButtonPatch[\s\S]{0,600}NRemoteLobbyPlayerContainer') {
        throw '踢人补丁又挂在 NRemoteLobbyPlayerContainer.OnPlayerConnected 上了（那里拿不到行）'
    }
    'NRemoteLobbyPlayer._Ready → ✕ → RemoveMember ✔'
}

Check '准备：按编辑对象分别准备，并照原版触发开局' {
    if ($text -notmatch 'class LocalPartySetReadyPatch') { throw '缺 SetReady 重定向补丁' }
    if ($text -notmatch 'SetReadyFor') { throw '没有 SetReadyFor' }
    $b = Get-MethodBody 'internal static void SetReadyFor'
    if ($b -notmatch 'LobbyListener') { throw 'SetReadyFor 没有通知界面（行上的"已准备"不会亮）' }
    if ($text -notmatch 'BeginRunForAllPlayersIfAllReady') { throw '没有沿用原版的"全员就绪→开局"检查' }
    $p = Get-MethodBodyIn 'class LocalPartySetReadyPatch' 'private static bool Prefix(StartRunLobby __instance, bool ready'
    if ($p -notmatch 'GetEditTarget') { throw 'SetReady 前缀里没有取编辑对象' }
    if ($p -notmatch 'LocalPlayer\.id') { throw '缺少"编辑对象就是房主时走原版"的判断' }
    'SetReady → 编辑对象 → SetReadyFor → 全员就绪开局 ✔'
}

Check '点准备后界面仍可继续操作（不会锁死角色网格）' {
    if ($text -notmatch 'class LocalPartyEmbarkPatch') { throw '缺 OnEmbarkPressed 的恢复补丁' }
    $b = Get-MethodBodyIn 'class PartyCharSelect' 'internal static void RestoreAfterReady(Node? screen)'
    if ($b -notmatch 'IsAboutToBeginGame') { throw '没有"全员就绪就别动"的判断' }
    if ($b -notmatch '_readyAndWaitingContainer|ReadyAndWaiting') { throw '没有收起"等待其他玩家"面板' }
    if ($b -notmatch 'Enable\(\)') { throw '没有重新启用角色按钮/返回键' }
    '准备后网格/返回键恢复，等待面板收起 ✔'
}

Check '切人可见：原版多人头像条 + 点头像切人 + 当前高亮' {
    if ($text -notmatch 'class PartyAvatarRow') { throw '缺 PartyAvatarRow（复用原版头像条）' }
    if ($text -notmatch 'NMultiplayerPlayerStateContainer') { throw '没接原版头像条容器' }
    $e = Get-MethodBody 'internal static void Ensure(RunState'
    if ($e -notmatch 'Initialize\(runState\)') { throw '队伍 >1 但头像条没建出来时没有调原版 Initialize' }
    if ($e -notmatch 'GetChildCount') { throw '没有"已建过就别重建"的判断（会重复建行/重复连信号）' }
    $b = Get-MethodBody 'private static void BindRows(NMultiplayerPlayerStateContainer container'
    if ($b -notmatch 'TrySwitchByUser|SwitchTo') { throw '点头像没有切到那名角色' }
    if ($b -notmatch 'Hitbox') { throw '没有挂在原版头像的 Hitbox 上' }
    if ($b -notmatch 'HasMeta|LocalPartyAvatarBound') { throw '没有防重复绑定（每帧都会再连一次信号）' }
    $s = Get-MethodBody 'internal static void SetCurrent(Player'
    if ($s -notmatch 'OnCreatureHovered') { throw '当前操控者没有高亮' }
    if ($s -match 'OnCreatureUnhovered') { throw '仍在把别人按成未悬停（原版会因此淡出他们的血条数字）' }
    if ($s -notmatch '_currentNetId') { throw '没有缓存（每帧重复设高亮会抖）' }
    '头像条 Initialize → 点击 SwitchTo → 当前 OnCreatureHovered ✔'
}

Check '切人搬牌不建牌（手牌彻底不重建）' {
    if ($text -match 'private static void ClearHand') { throw 'ClearHand 还在（整手拆掉 = 抽搐的根源）' }
    $b = Get-MethodBody 'public static void Rebind(NCombatUi ui, CombatState state, Player player'
    if ($b -notmatch 'SyncHand') { throw 'Rebind 里没有搬牌逻辑' }
    if ($b -match 'NCard\.Create') { throw 'Rebind 里还在新建卡牌节点（会从左上角飞入）' }
    if ($b -notmatch 'if \(_boundNetId != player.NetId\)') { throw '没有"只在换人时动一次"的判断' }
    $s = Get-MethodBody 'private static void SyncHand'
    if ($s -notmatch 'FindOnTable') { throw '没有复用桌面上已有的同一张牌的节点' }
    if ($s -notmatch 'hand\.Remove') { throw '不属于新玩家的牌没有按原版 Remove 摘掉' }
    if ($s -notmatch 'QueueFreeSafely') { throw '摘下来的牌没有交回 NodePool（见 Node Pooling 那一条）' }
    if ($s -notmatch 'IsInPlayQueue') { throw '没有挡"待出牌队列里的牌不能抢"（抢走那张牌会卡在队列槽位=屏幕外）' }
    $r = Get-MethodBody 'public static void RefreshIfDesynchronized'
    if ($r -notmatch 'SyncHand') { throw '失同步修复没有走搬牌（仍在重建）' }
    if ($r -match 'SwitchTo') { throw '失同步修复仍在 SwitchTo（会整手重建，奇巧/指定消耗就会抖）' }
    if ($r -notmatch 'HandIsStale') { throw '失同步判定没有按模型比对' }
    'SyncHand: FindOnTable 复用 + hand.Remove 摘牌 + 队列保护；修复路径同样不重建 ✔'
}

Check '抽牌动画不被切人打断（不再强摆位）' {
    # SnapHandIntoPlace 会把 holder 直接摆到最终位置并 SetScaleInstantly：
    # 那正是"第一回合抽牌动画被跳过"的根因，也让牌在动画中途被收走。
    if ($text -match 'SnapHandIntoPlace') { throw 'SnapHandIntoPlace 还在（会跳掉抽牌动画）' }
    $r = Get-MethodBody 'public static void RefreshIfDesynchronized'
    # 反编译会把 const 折成立面值：DesyncFramesBeforeRepair=20 → "++_desyncFrames >= 20"
    if ($r -notmatch '\+\+_desyncFrames >= 20') { throw '修复没有等待窗口（动画途中就会动手）' }
    $h = Get-MethodBody 'private static bool HandIsStale'
    if ($h -notmatch 'IsAwaitingPlay') { throw '判定没有排除拖动/排队中的牌（会一直误判 → 每 5 帧修一次）' }
    if ($h -notmatch 'GetCardHolder') { throw '判定没有覆盖"牌在模型里却没有节点"' }
    $b = Get-MethodBody 'public static void Rebind(NCombatUi ui, CombatState state, Player player'
    $stale = $b.IndexOf('HandIsStale')
    # 实参名会被反编译改名（combat），所以只认调用本身
    $sync = $b.IndexOf('SyncHand(')
    if ($stale -lt 0) { throw 'Rebind 没有先判断是否真的对不上' }
    if ($sync -lt 0 -or $sync -lt $stale) { throw 'Rebind 无条件搬牌（开场第一次绑定会把正在飞进来的牌收走）' }
    '无 Snap / 有等待窗口 / 先判定后搬牌 ✔'
}

Check '手牌节点按官方文档交回 NodePool（不再自己藏节点）' {
    # BaseLib Wiki → Utilities → Node Pooling 原文：
    #   "if your node implements IPoolable, you always use NodePool.Get<NodeType>() to obtain new instances,
    #    and your node is always removed from the scene tree through MegaCrit's extension methods defined in
    #    GodotTreeExtensions like FreeSafely … These extension methods return any IPoolable removed from the
    #    scene tree to the pool."
    # NCard 就是 IPoolable。自己把节点摘下来藏着（旧 Park/TakeParked）等于绕开池子：漏节点、还能被原版二次
    # 释放（日志 "Tried to free object NCard back to pool" / "Attempted to free invalid ID"）。
    $s = Get-MethodBody 'private static void SyncHand'
    if ($s -notmatch 'QueueFreeSafely') { throw '摘下来的牌没有交回 NodePool（QueueFreeSafely）' }
    if ($s -notmatch 'NCard\.Create') { throw '缺的牌没有走 NCard.Create（从池里取）' }
    foreach ($dead in @('LocalPartyParkedCard', 'TakeParked', 'private static void Park(')) {
        if ($text -match [regex]::Escape($dead)) { throw "自己藏节点的老实现还在：$dead" }
    }
    'hand.Remove → QueueFreeSafely 回池；缺牌 → NCard.Create 取池 ✔'
}

Check '切人后所有缓存本地 id 的 synchronizer 都跟着改' {
    $b = Get-MethodBody 'private static void RewriteSynchronizerLocalPlayerIds'
    if ($b -notmatch 'GetMembers') { throw '只扫了属性（synchronizer 也可能挂在字段上）' }
    if ($b -notmatch '_localPlayerId') { throw '没有重写 _localPlayerId' }
    if ($b -notmatch 'Rewrote the cached local player id') { throw '没有统计/日志（字段改名时无从发现）' }
    'RunManager 成员全扫 → 重写 _localPlayerId → 打印条数 ✔'
}

Check 'v0.11.7 的 PickUnusedCharacter 已移除（幽灵行嫌疑）' {
    # 它在"行刚建好那一刻"改玩家数据（ChangeCharacter → PlayerChanged）；
    # 没生效的那次，那一行就停在"职业没填"的状态 → 空白占位。
    if ($text -match 'PickUnusedCharacter') { throw 'PickUnusedCharacter 还在产物里（v0.11.7 的这处已撤回）' }
    $b = Get-MethodBody 'internal static bool AddMember'
    if ($b -notmatch 'RaisePlayerConnected') { throw 'AddMember 里没有通知界面建行' }
    '新成员只走 RaisePlayerConnected，不再改职业 ✔'
}

Check '星辉跟着新操控者（订阅 + 让位 + 残留特效）' {
    # 原版 NStarCounter.Initialize 不会处理"同一个节点换人"：
    # _isListeningToCombatState 一旦为 true 就再也不订阅，于是界面是新角色、数据还挂着上一个人的事件。
    $b = Get-MethodBody 'private static void RebindStarCounter'
    if ($b -notmatch 'DetachStarListener') { throw '换人前没有解除上一个人的 StarsChanged 订阅' }
    if ($b -notmatch 'Initialize\(player\)') { throw '没有把星辉计数器重新绑到新操控者' }
    if ($b -notmatch 'ClearStarGainVfx') { throw '没有清掉上一个人留下的星辉获得特效' }
    $d = Get-MethodBody 'private static void DetachStarListener'
    if ($d -notmatch 'StarsChangedEvent') { throw '解除订阅时没有碰 StarsChanged' }
    # 字段名只出现在静态初始化里；方法体里是通过 StarListeningField.SetValue(counter, false) 复位的
    if ($d -notmatch 'StarListeningField\.SetValue\(counter, false\)') { throw '没有把 _isListeningToCombatState 复位（原版就卡在这个字段上）' }
    $p = Get-MethodBody 'private static void PlaceEnergyCounter'
    if ($p -notmatch 'ShouldAlwaysShowStarCounter') { throw '没有按"这个角色总有星辉"判断' }
    if ($p -notmatch '100f, 806f') { throw '没有照原版 Activate 把能量球右移到 (100,806) 给星辉让位（星辉会落在球底下/屏幕外）' }
    'Detach → Initialize → 清特效 → 能量球让位 ✔'
}

Check '奖励界面按人切（不再替别人选奖励）' {
    if ($text -match 'class SequentialPartyRewardsPatch') { throw '旧的"整轮顺序发放"补丁还在（自己生成奖励集，后端记录会错乱）' }
    if ($text -match 'class RewardProceedOwnerPatch') { throw '旧的跳过改道补丁还在（只为旧顺序补丁服务）' }
    $s = Get-MethodBody 'public static void SwitchTo(Player player, bool refreshCombatUi, bool showMessage'
    if ($s -notmatch 'PartyRewardsFlow\.OnLocalPlayerChanged') { throw '切人时没有把奖励界面换到新操控者' }
    $o = Get-MethodBody 'internal static void OnLocalPlayerChanged'
    if ($o -notmatch 'FindOpenRewardsScreen') { throw '没有找当前打开的奖励界面' }
    if ($o -notmatch 'CancelForeignCardReward') { throw '没有处理"上一个操控者正在选牌"' }
    if ($o -notmatch 'ShowPendingFor') { throw '没有把新操控者未领的那一份弹出来' }
    $f = Get-MethodBody 'private static NRewardsScreen? FindOpenRewardsScreen'
    if ($f -notmatch 'NRewardsScreen') { throw '找的不是原版奖励界面' }
    $c = Get-MethodBody 'private static void CancelForeignCardReward'
    if ($c -notmatch 'NCardRewardSelectionScreen') { throw '没有认出原版选牌界面' }
    if ($c -notmatch 'SetResult') { throw '没有按"取消"结束选牌（直接销毁会让原版吃到 TaskCanceledException）' }
    $h = Get-MethodBody 'private static void HideAlreadyTaken'
    if ($h -notmatch 'SuccessfullySelected') { throw '重新弹出时没有过滤已领取的奖励（会重复领取）' }
    if ($h -notmatch 'RewardCollectedFrom') { throw '没有走原版的"已领取"路径收按钮' }
    $p = Get-MethodBody 'internal static RewardsSet? StackedSetFor'
    if ($p -notmatch 'RewardsSetSynchronizer') { throw '没有以后端奖励栈为准（自己记账会和原版对不上）' }
    $q = Get-MethodBody 'internal static RewardsSet? PendingSetFor'
    if ($q -notmatch 'IsConfirmed') { throw '待领判定没有排除已经按过「继续」的那份' }
    '切人 → 收起别人的界面 → 弹出自己的那一份 ✔'
}

Check '退房前先把还没领奖励的队员切过去' {
    if ($text -notmatch 'class LocalPartyRewardsProceedPatch') { throw '缺「继续」拦截补丁' }
    $p = Get-MethodBodyIn 'class LocalPartyRewardsProceedPatch' 'private static bool Prefix()'
    if ($p -notmatch 'TryAdvanceToNextMember') { throw '没有"还有人没领就先别走"的逻辑' }
    $t = Get-MethodBody 'internal static bool TryAdvanceToNextMember'
    if ($t -notmatch 'PendingSetFor') { throw '没有按后端奖励栈判断谁还没领' }
    if ($t -notmatch 'SwitchTo') { throw '没有切到还没领的人' }
    if ($t -notmatch 'return false') { throw '切不过去时没有放行（会卡在一张点过「继续」的界面上）' }
    'ProceedFromTerminalRewardsScreen → 还有人就切过去并拦下退房 ✔'
}

Check '商店：一个人买完自动轮到下一个' {
    if ($text -notmatch 'class PartyMerchantFlow') { throw '缺商店轮换逻辑' }
    if ($text -notmatch 'class LocalPartyMerchantProceedPatch') { throw '缺 NMerchantRoom.OnProceedButtonReleased 的补丁' }
    $p = Get-MethodBodyIn 'class LocalPartyMerchantProceedPatch' 'private static bool Prefix()'
    if ($p -notmatch 'TryAdvance') { throw '「继续」没有走轮换判断' }
    $t = Get-MethodBody 'internal static bool TryAdvance'
    if ($t -notmatch 'MerchantRoom') { throw '没有限定在商店房间（别在别处拦「继续」）' }
    if ($t -notmatch 'Shopped') { throw '没有记录谁已经买过' }
    if ($t -notmatch 'SwitchTo') { throw '没有切到下一位还没买的队员' }
    if ($t -notmatch 'Reset\(\)') { throw '全员买完没有清状态（下一条命/下一间店会记错）' }
    'OnProceedButtonReleased → 还有人没买就切过去，全员买完才走原版 Proceed ✔'
}

Check '结束回合的自动换人不靠轮询（切回去不会被踢回来）' {
    # 轮询里"他还准备着就切走"会一直生效：玩家按 F1 切回刚结束回合的人，33ms 后又被踢回去。
    if ($text -match 'AutoSwitchEndedPlayer') { throw 'Poll 里仍在轮询"已经结束回合就切走"（切回刚结束回合的人会被立刻踢走）' }
    $p = Get-MethodBody 'private static void Poll'
    if ($p -match 'IsPlayerReadyToEndTurn') { throw 'Poll 仍在按"已结束回合"自动切人' }
    $e = Get-MethodBody 'public static void OnPlayerEndedTurn'
    if ($e -notmatch 'SwitchToNextAvailable') { throw '事件驱动的自动换人没了（结束回合后不会自动换人）' }
    if ($e -notmatch 'AutoSwitchAfterEndTurn') { throw '没有读配置开关' }
    '自动换人只挂 PlayerEndedTurn 事件；Poll 不再抢人 ✔'
}

Check '钥匙队伍共享（Act4 心脏模组按"全队每人都要有钥匙"判定）' {
    # 证据：反编译工坊 3747537811 Act4Heart 的 KeyDoor.EveryoneHasAllKeys：
    #   foreach (Player player in RunManager.Instance.State.Players) if (player.GetRelic<EmeraldKey>() == null …) return false;
    # 只要有一个队员没拿齐三把钥匙，门就是「需要全部 3 把钥匙」。
    if ($text -notmatch 'class PartyKeyShare') { throw '缺钥匙共享逻辑（P2 拿齐了钥匙，门仍然按 P1 的空钥匙判定为未解锁）' }
    $b = Get-MethodBody 'private static void OnRelicObtained'
    if ($b -notmatch 'EndsWith\("Key"') { throw '没有按名字识别三把钥匙' }
    if ($b -notmatch 'HasKeyOfType') { throw '没有跳过"已经有这把钥匙"的队员（会重复发放）' }
    $g = Get-MethodBody 'private static void Give'
    if ($g -notmatch 'ObtainGeneric') { throw '没有走原版 RelicCmd.Obtain<T>(Player) 发放' }
    if ($g -notmatch 'Key relic') { throw '没有打点日志（发不出去时无从发现）' }
    $a = Get-MethodBody 'public static void ArmForRun'
    if ($a -notmatch 'PartyKeyShare\.Hook') { throw '开局没有给队员挂上钥匙共享' }
    $r = Get-MethodBody 'public static void ResetAfterRun'
    if ($r -notmatch 'PartyKeyShare\.Reset') { throw '退局没有解除订阅' }
    'RelicObtained → 复制给其他队员（RelicCmd.Obtain）✔'
}

Check '手牌被挤到屏幕外：自动重排 + 取证' {
    # 用户实测：出现后"切一次人就回来" —— 切人做的正是原版 RefreshLayout。
    # 所以把这件事做成自动的，并记下是哪张牌、差多少，下次出现时日志直接指认。
    $g = Get-MethodBody 'public static void GuardHandLayout'
    if ($g -notmatch 'HandPosHelper\.GetPosition') { throw '没有按原版槽位比对（不知道"应该在哪"）' }
    if ($g -notmatch 'ForceRefreshCardIndices') { throw '没有走原版重排（自救动作）' }
    if ($g -notmatch 'Hand card squeezed out of place') { throw '没有打点（下次出现时无从指认是哪张牌）' }
    if ($g -notmatch 'IsAwaitingPlay') { throw '没有排除拖动/排队中的牌（会误判）' }
    $p = Get-MethodBody 'private static void Poll'
    if ($p -notmatch 'GuardHandLayout') { throw 'Poll 没有调用自愈检查' }
    '比 HandPosHelper 槽位 → 连续 20 帧偏 >300px → 重排 + 日志 ✔'
}

Check '牌节点被释放后不会把修复路径一起带走（"牌消失刷不回来"）' {
    # "Tried to free object NCard back to pool" 之后 holder 里留着的是已释放节点的引用，
    # 直接读 .Model 会抛 ObjectDisposedException，而它在 SyncHand/HandIsStale 外层被 catch 住 →
    # 整次修复中断，那张牌再怎么切人都不会回来。
    $m = Get-MethodBody 'private static CardModel? ModelOf'
    if ($m -notmatch 'IsInstanceValid') { throw 'ModelOf 没有校验节点是否还活着' }
    if ($m -notmatch 'catch') { throw 'ModelOf 没有兜异常' }
    $h = Get-MethodBody 'private static bool HandIsStale'
    if ($h -notmatch 'ModelOf') { throw 'HandIsStale 仍在直接读 CardNode.Model' }
    $s = Get-MethodBody 'private static void SyncHand'
    if ($s -notmatch 'Dropping a hand holder whose card node is gone') { throw 'SyncHand 没有"丢掉坏 holder 并重建"的分支' }
    if ($s -notmatch 'Could not evict a stale hand holder') { throw 'SyncHand 逐个 holder 没有兜异常（一个坏 holder 会中断整次搬运）' }
    $g = Get-MethodBody 'public static void GuardHandLayout'
    if ($g -notmatch 'ModelOf') { throw 'GuardHandLayout 打日志时仍在直接读 CardNode.Model' }
    'ModelOf 校验 + 坏 holder 丢弃 + 逐个兜异常 ✔'
}

Check '没有留死的实现（删掉而不是禁用）' {
    foreach ($dead in @('_boundHandSignature', 'ForgetCurrent', 'ClearHand', 'SnapHandIntoPlace', 'AutoSwitchEndedPlayer', 'SequentialPartyRewardsPatch', 'RewardProceedOwnerPatch', 'PickUnusedCharacter')) {
        if ($text -match [regex]::Escape($dead)) { throw "死代码还在产物里：$dead" }
    }
    '无残留死符号 ✔'
}

Check '队员的 creature 按本机玩家对待（血条不再被藏起来）' {
    # 原版 NCreature._Ready：
    #   bool flag2 = Entity.IsPlayer && !LocalContext.IsMe(Entity);
    #   _isRemotePlayerOrPet = flag2 || flag;  if (_isRemotePlayerOrPet) _stateDisplay.HideImmediately();
    # 联机时"不是本机 → 藏血条"是对的；我们全队由本机操控，队员被当成远端玩家 →
    # 用户实测"P2 血条有时被隐藏、晃一下才回来"（悬停 P2 又会把 P1 的血条 AnimateOut）。
    if ($text -notmatch 'class LocalPartyCreatureLocalPatch') { throw '缺 NCreature._Ready 的补丁' }
    # 字段名只出现在 AccessTools.Field 的字符串字面量里（方法体里是 RemotePlayerOrPetField.SetValue）
    if ($text -notmatch '_isRemotePlayerOrPet') { throw '补丁没有指向 _isRemotePlayerOrPet（改错字段等于没改）' }
    $p = Get-MethodBodyIn 'class LocalPartyCreatureLocalPatch' 'private static void Postfix(NCreature __instance'
    if ($p -notmatch 'MakeLocal') { throw 'Postfix 没有调用 MakeLocal' }
    $m = Get-MethodBodyIn 'class PartyCreatureLocal' 'internal static void MakeLocal(NCreature'
    if ($m -notmatch 'RemotePlayerOrPetField\.SetValue') { throw 'MakeLocal 没有清掉 _isRemotePlayerOrPet' }
    if ($m -notmatch 'AnimateInStateDisplayForCombatStart') { throw '清掉标记后没有把血条重新入场（会被 HideImmediately 留在隐藏状态）' }
    $c = Get-MethodBodyIn 'class PartyCreatureLocal' 'internal static bool IsPartyMember(Creature'
    if ($c -notmatch 'PetOwner') { throw '队员的宠物没有一起算进来（宠物血条/可选中同样跟着主人走）' }
    '_Ready → MakeLocal → 清标记 + 血条入场；队员与其宠物都算本机 ✔'
}

Check '队员的宠物可悬停/可选中（只放宽"主人是不是本机"这一条）' {
    # 原版 NCreature.UpdateInteractability：
    #   else if (Entity.IsPet && !LocalContext.IsMe(Entity.PetOwner)) → 关（连 Hitbox 的 MouseFilter 都设成 Ignore）
    # 队员的宠物永远命中这条 → 换人后宠物点不到、没有悬停说明。
    if ($text -notmatch 'class LocalPartyPetInteractablePatch') { throw '缺 UpdateInteractability 的补丁' }
    $p = Get-MethodBodyIn 'class LocalPartyPetInteractablePatch' 'private static bool Prefix(NCreature __instance, bool changeVisibilityImmediately'
    if ($p -notmatch 'OverrideInteractability') { throw 'Prefix 没有走 OverrideInteractability' }
    $o = Get-MethodBodyIn 'class PartyCreatureLocal' 'internal static bool OverrideInteractability(NCreature'
    if ($o -notmatch 'PetOwner') { throw '没有判定"主人是队员"' }
    if ($o -notmatch 'SetIsInteractableInternal') { throw '没有走原版 SetIsInteractableInternal（自己摆 Visible/MouseFilter 会和原版分叉）' }
    if ($o -notmatch 'IsInteractable') { throw '没有保留"怪物自身不可交互"这一条' }
    if ($o -notmatch 'return true') { throw '非队员宠物没有放回原版' }
    '队员宠物：按"本机宠物"判定；其余一律交回原版 ✔'
}

Check '商店轮换只弹一条横幅（不再 P1: P1 连弹两次）' {
    # 用户 02:05 日志 13006/13007 两行 "P1: P1"：SwitchTo(showMessage: true) 弹一次，
    # TryAdvance 里又补了一次 ShowPartyNotice。
    $t = Get-MethodBody 'internal static bool TryAdvance'
    if ($t -match 'ShowPartyNotice') { throw 'TryAdvance 还在自己补一条横幅（会和 SwitchTo 的那条重复）' }
    if ($t -notmatch 'SwitchTo') { throw '切错方法体了' }
    'TryAdvance 只走 SwitchTo 的那条横幅 ✔'
}

Check '切人横幅场景开局预加载（不再每次同步读盘）' {
    # 日志里 "Asset not cached: res://scenes/vfx/vfx_fullscreen_text.tscn" 出现 5 次：
    # NFullscreenTextVfx.Create 走 PreloadManager.Cache.GetScene，未命中就同步加载。
    $w = Get-MethodBody 'private static void WarmBannerScene'
    if ($w -notmatch 'vfx_fullscreen_text\.tscn') { throw '预加载的不是切人横幅用的那个场景' }
    if ($w -notmatch 'SetAsset') { throw '没有写回 AssetCache（预加载等于白做）' }
    if ($w -notmatch 'ContainsKey') { throw '没有先查缓存（每次切人都重新 Load 一次）' }
    $s = Get-MethodBody 'private static void ShowSwitchMessage'
    if ($s -notmatch 'WarmBannerScene') { throw 'ShowSwitchMessage 没有预热（缓存被清后仍会同步读盘）' }
    $a = Get-MethodBody 'public static void ArmForRun'
    if ($a -notmatch 'WarmBannerScene') { throw '开局没有预热' }
    'ArmForRun → WarmBannerScene → AssetCache.SetAsset ✔'
}

Check '运行中的版本在游戏内可查（切人按钮悬停提示）' {
    # 用户 2026-11-30 02:05 那局日志 8254 行写的是 v0.11.21，而我上一轮装进去的是 v0.11.24 ——
    # 换了 dll 但没重启游戏，进程里一直是旧的。"这一局到底跑的哪一版"必须能当场确认，
    # 不能只能翻日志。悬停左下角「切换队员」按钮即可，版本取自程序集而不是写死字符串。
    $b = Get-MethodBody 'private static void UpdateSwitchButton'
    if ($b -notmatch 'TooltipText') { throw '切人按钮没有设置 TooltipText' }
    if ($b -notmatch 'GetName\(\)\.Version') { throw '提示里的版本不是读程序集（写死会和实际 dll 不一致）' }
    'TooltipText = … LocalParty v{Assembly.GetName().Version} ✔'
}

Check '界面按人独立：切人时收掉别人的地图、补回自己的' {
    # 用户实测：P2 开地图 → 切 P1，P1 也在地图上；P1 关掉，P2 就没界面了。
    # 更硬的证据在 MapSelectionSynchronizer.PlayerVotedForMapCoord：
    #   if (_votes.All(p => p.HasValue && p.mapGenerationCount == MapGenerationCount)) MoveToMapCoord();
    # 谁的界面被吞掉，谁的票就投不出去 → 整队不移动（"P2 卡在…"）。
    if ($text -notmatch 'class PartyScreenFlow') { throw '缺界面归属记录（PartyScreenFlow）' }
    $o = Get-MethodBodyIn 'class PartyScreenFlow' 'internal static void OnLocalPlayerChanged(Player'
    if ($o -notmatch 'SyncMapScreen') { throw '切人时没有同步地图界面' }
    $s = Get-MethodBodyIn 'class PartyScreenFlow' 'private static void SyncMapScreen(Player'
    if ($s -notmatch 'IsOpen') { throw '没有先看地图是否真的开着' }
    if ($s -notmatch '\.Close\(') { throw '没有收掉上一个人的地图' }
    if ($s -notmatch '\.Open\(') { throw '没有把新操控者自己的地图补回来' }
    if ($s -notmatch 'ClosingFor') { throw '关地图时没有记到原主人名下（会被算成新操控者关的）' }
    if ($text -notmatch 'class LocalPartyMapScreenOpenPatch') { throw '缺 NMapScreen.Open 的记账补丁' }
    if ($text -notmatch 'class LocalPartyMapScreenClosePatch') { throw '缺 NMapScreen.Close 的记账补丁' }
    $w = Get-MethodBody 'public static void SwitchTo(Player player, bool refreshCombatUi, bool showMessage'
    if ($w -notmatch 'PartyScreenFlow\.OnLocalPlayerChanged') { throw 'SwitchTo 没有调用界面同步' }
    '地图记在"谁开的"名下；切人 → 收别人的 + 补自己的 ✔'
}

Check '地图节点：当前操控者就是队长，票复制给全队但不等票' {
    # 用户明确要求：地图节点不需要等票数；队长 = 当前操控的角色（不是固定第 0 号）。
    # 原版要 _votes.All(p => p.HasValue) 才 MoveToMapCoord，所以同一帧把这一票补齐，不产生等待。
    $b = Get-MethodBodyIn 'class LeaderOnlyMapSelectionPatch' 'private static bool Prefix(MapSelectionSynchronizer __instance, ref Player player'
    if ($b -match 'SwitchTo') { throw '投票前缀仍在 SwitchTo（会替玩家切人 = 同一性串台）' }
    if ($b -match 'LocalContext\.NetId =') { throw '仍在改写 LocalContext.NetId（队长应该是当前操控者，不需要伪造）' }
    if ($b -notmatch 'PlayerVotedForMapCoord') { throw '没有把这一票复制给其他队员（原版 All() 永远不成立 → 全队不移动）' }
    if ($b -notmatch 'LocalContext\.NetId\.GetValueOrDefault') { throw '没有按"当前操控者"判定谁在投票' }
    if ($text -match 'WithLeaderAsLocalPlayer') { throw '旧的"临时指向队长"那套还在（已经不需要了）' }
    '只复制当前操控者的票：立即移动、不改操控权 ✔'
}

Check '升幕：有奖励的人接手，没奖励的人代确认（v0.23.5 兜底，用户 06:05 拍板）' {
    # 05:30 日志（最终 BOSS）：两人都按了继续，ActChangeSynchronizer 只记到 1 票 → 卡死。
    # v0.23.5 靠两条越过去：真有奖励没领的人 → 交给他；其余（含已死）→ 替他确认。
    # 0.23.6 试过"每人自己按继续"，结果是把人卡在 BOSS 房间 —— 已回滚（用户 06:05）。
    if ($text -match 'class LeaderOnlyActChangePatch') { throw '旧的"队长替全队就绪"补丁还在' }
    if ($text -notmatch 'class LocalPartyActChangeHandOverPatch') { throw '缺 SetLocalPlayerReady 的接管补丁' }
    $a = Get-MethodBody 'internal static void AfterLocalReady(ActChangeSynchronizer synchronizer'
    if ($a -notmatch 'PendingSetFor') { throw '没有按"他还有没有奖励没领"区分' }
    if ($a -notmatch 'OnPlayerReady') { throw '没有替"没有奖励可领/已死"的人确认（升幕会缺票卡死）' }
    if ($a -notmatch 'IsAlreadyReady') { throw '确认前没有跳过已经就绪的人（会重复投票）' }
    if ($a -notmatch 'SwitchTo') { throw '有奖励要领的人没有把操控权交过去' }
    if ($text -match 'FindNextUnready') { throw '0.23.6 那套"切给下一位未确认"还在（会把出幕卡死）' }
    if ($text -notmatch '_readyPlayers') { throw '反射字段名不是 _readyPlayers（改名后这里会静默失效）' }
    $r = Get-MethodBody 'private static bool IsAlreadyReady(ActChangeSynchronizer synchronizer, RunState runState, Player player)'
    if ($r -notmatch 'ReadyPlayersField') { throw '没有读原版就绪表（自己记账会和原版对不上）' }
    '有奖励 → 交给本人；没奖励/已死 → 代确认；已就绪 → 跳过 ✔'
}

Check '自动接手：挂在同步器事件上（不轮询）' {
    # 用户 04:20 的两条要求：① 事件/奖励/火堆/赐福"选完要自动转到下一位"；② 不许轮询。
    # 官方文档 RitsuLib「Lifecycle Events」原文：
    #   "Use lifecycle events when a mod needs game timing but does not need to own a Harmony patch."
    # 所以时机全部来自游戏自己的事件（0.114 反编译的 public event）：
    #   RestSiteSynchronizer.AfterPlayerOptionChosen / EventSynchronizer.PlayerVoteChanged /
    #   TreasureRoomRelicSynchronizer.VotesChanged；奖励与换幕用各自方法的 postfix。
    if ($text -notmatch 'class PartyAutoAdvance') { throw '缺自动接手（PartyAutoAdvance）' }
    $h = Get-MethodBody 'internal static void Hook(RunManager'
    if ($h -notmatch 'AfterPlayerOptionChosen') { throw '没有订阅火堆的"选项已选"事件' }
    if ($h -notmatch 'PlayerVoteChanged') { throw '没有订阅事件的"投票变化"事件' }
    if ($h -notmatch 'VotesChanged') { throw '没有订阅宝箱的"投票变化"事件' }
    $p = Get-MethodBody 'private static void Poll'
    if ($p -match 'PartyAutoAdvance') { throw 'Poll 里还在驱动自动接手（用户明确不要轮询）' }
    # v0.23.1：挂载点从 ArmForRun（CreateForNewRun 内部，同步器还没建）挪到 SetRun（Launch 之后），
    # 否则三个同步器全是 null，订阅等于没订（日志：rest=False, events=False, treasure=False）。
    $s0 = Get-MethodBody 'public static void SetRun(RunState state, bool active)'
    if ($s0 -notmatch 'PartyAutoAdvance\.Hook') { throw 'SetRun（Launch 之后）没有挂上事件订阅' }
    $e = Get-MethodBody 'internal static void Evaluate(string reason)'
    if ($e -notmatch 'HasPendingDecision') { throw '没有判定"还有没有待决策"' }
    $d = Get-MethodBody 'private static bool HasPendingDecision(RunState runState, Player player'
    if ($d -notmatch 'EventRoom') { throw '没有覆盖事件' }
    if ($d -notmatch 'RestSiteRoom') { throw '没有覆盖火堆' }
    if ($d -notmatch 'PendingSetFor') { throw '没有覆盖奖励' }
    '同步器事件 → Evaluate（无轮询）✔'
}

Check '切人不受限制：随时可切，必要时撤销结束回合' {
    # 用户改口（2026-11-30 04:09）："切换队员应该是随时能切换的！不受限制的！"
    #   —— 上一轮那道"事件/火堆已选完就不能切"的闸门（PartyDecisionFlow）已整份删除。
    #   而且"P1 结束回合后想起还有药没用"这种情况，切回去要能把结束回合撤掉（原版 TryUndoReadyToEndTurn）。
    if ($text -match 'PartyDecisionFlow') { throw '切人闸门（PartyDecisionFlow）还在' }
    $s = Get-MethodBody 'public static bool TrySwitchByUser(Player player, bool showMessage'
    if ($s -match 'CanSwitchTo') { throw 'TrySwitchByUser 仍在过闸门' }
    if ($s -notmatch 'unEndTurn: true') { throw '主动切人没有带"允许撤销结束回合"' }
    $u = Get-MethodBody 'private static void TryUndoEndTurn(Player player'
    if ($u -notmatch 'IsPlayerReadyToEndTurn') { throw '没有先判断这个人是不是已经结束回合' }
    if ($u -notmatch 'CanUnEndTurn') { throw '没有尊重原版不允许撤销的情况（Void Form / Paels Eye）' }
    if ($u -notmatch 'TryUndoReadyToEndTurn') { throw '没有走原版撤销接口' }
    # 自动换人不能给别人白送一个回合：只挑还没结束回合的
    $e = Get-MethodBody 'public static void OnPlayerEndedTurn'
    if ($e -notmatch 'unEndTurn: false') { throw '自动换人也会撤销别人的结束回合（等于白送一回合）' }
    # 拖动/选牌中也允许切（用户 04:20：那个人只是"暂停"，状态留在游戏里）
    $w = Get-MethodBody 'public static void SwitchTo(Player player, bool refreshCombatUi, bool showMessage'
    if ($w -match 'Ignored party switch') { throw '仍在拦截"出牌/选牌中切人"' }
    if ($w -notmatch 'Switching while a card play') { throw '没有留下"牌局状态保持不动"的打点' }
    '无闸门 + 主动切人撤销结束回合 + 自动换人不撤销 + 选牌中也可切 ✔'
}

Check '头像条只显示当前操控者那一格' {
    # 反编译会把 `bool isCurrent = …; Visible = isCurrent; if (isCurrent)` 折成
    #   (((CanvasItem)val2).Visible = val2.Player == current) && → OnCreatureHovered()
    # 局部变量名是反编译器生成的，所以只认结构：Visible = <某人的>.Player == current
    $s = Get-MethodBody 'internal static void SetCurrent(Player'
    if ($s -notmatch 'Visible = [\w\.]*Player == current') { throw '没有按当前操控者隐藏其它格子' }
    if ($s -notmatch 'OnCreatureHovered') { throw '切错方法体了（当前操控者那格要高亮）' }
    $e = Get-MethodBody 'internal static void Ensure(RunState'
    if ($e -notmatch '_currentNetId = null') { throw '重建头像条后没有让下一轮重新设可见性（新格子会全露出来）' }
    'SetCurrent: Visible = (state.Player == current) ✔'
}

Check '升级兜底（0.23.5 语义，用户 06:05 定稿）：领完就换人 + 没奖励的替他确认' {
    # 用户 06:05：「回滚到 23.5 得了 —— 目前的尝试在思路上胜利，在结果上被完爆」。
    # 0.23.6 那套"只在按继续时换人"会让每个人都要自己按一次继续，
    # 而升幕的确认就挂在那颗按钮上 → 只记到一票 → 卡在 BOSS 房间。v0.23.5 靠下面两条越过去：
    if ($text -notmatch 'class LocalPartyRewardsAutoAdvancePatch') { throw '缺"领完就换人"（0.23.5 语义）' }
    $p = Get-MethodBodyIn 'class LocalPartyRewardsAutoAdvancePatch' 'private static void Postfix(NRewardsScreen __instance'
    if ($p -notmatch 'IsComplete') { throw '没有判断"这一份已经领完"' }
    if ($p -notmatch 'TryAdvanceToNextMember') { throw '没有切到下一位' }
    $t = Get-MethodBody 'internal static bool TryAdvanceToNextMember('
    if ($t -notmatch '_advancing') { throw '没有防重入（ShowPendingFor 会再触发 RewardCollectedFrom → 闭环）' }
    if ($t -notmatch 'finally') { throw '防重入标记没有在 finally 里复位' }
    $ps = Get-MethodBody 'internal static RewardsSet? PendingSetFor(Player player)'
    # 2026-12-02 用户报「2 人双双跳过拿取卡牌后卡住/奖励跑到新房间结算」：
    # 旧判据是 AllRewardsSuccessfullySelected，而跳过卡牌时原版不置 SuccessfullySelected
    # （Reward.SelectUnsynchronized 只在 OnSelect 返回 true 时置位）→ 那份 set 永远"未领完"，
    # 两边互相认为对方还有奖励没领。现在改成"按过继续"的显式记账（ConfirmedSets）。
    if ($ps -match 'AllRewardsSuccessfullySelected') { throw '判据退回"领没领到"：跳过卡牌的人会被永久当成待领（两边互弹）' }
    if ($ps -notmatch 'IsConfirmed') { throw '没有用"按过继续"的记账来判定待领' }
    $mk = Get-MethodBody 'internal static void MarkConfirmed('
    if ($mk -notmatch 'ConfirmedSets') { throw '确认记账没有落到表里' }
    $a = Get-MethodBody 'internal static void AfterLocalReady(ActChangeSynchronizer synchronizer'
    if ($a -notmatch 'PendingSetFor') { throw '没有按"他还有没有待确认的奖励"区分' }
    if ($a -notmatch 'OnPlayerReady') { throw '没有替"没有奖励可领/已死"的人确认（升幕会缺票卡死）' }
    if ($a -notmatch 'IsAlreadyReady') { throw '确认前没有跳过已经就绪的人（会重复投票）' }
    '领完→换人 + 防重入 + 没奖励代确认 ✔'
}

Check '成员行不重叠：停掉换职业抖动 + 按真实行高重排' {
    # 用户 05:52 截图：添加新玩家后立刻改职业，房主与另一位的小人名/职业名叠在一起。
    # 反编译 NRemoteLobbyPlayer：SetCharacter 会把"当前 Position"存成 _originalPosition 并启动 0.4s 抖动，
    # 抖动期间 _Process 每帧 base.Position = _originalPosition + vector —— 覆盖容器布局，抖完也不复位。
    # 我们一次指派改两行（被指派的 + 恢复房主），新行还没排到位时快照就是排版前的值 → 永久重叠。
    if ($text -notmatch 'RequestRowRelayout') { throw '没有重排入口' }
    $r = Get-MethodBody 'internal static void RequestRowRelayout(Node? list, string reason)'
    if ($r -notmatch 'QueueSort') { throw '没有调原版容器自己的 QueueSort' }
    if ($r -notmatch 'CallDeferred') { throw '没有推到下一帧（同一帧里行还没量出高度）' }
    if ($r -notmatch 'CancelRowShakes') { throw '重排前没有停抖动（抖动每帧写 Position，会把排布盖掉）' }
    $c = Get-MethodBody 'internal static void CancelRowShakes()'
    if ($c -notmatch 'CancelShake') { throw '没有调用原版 CancelShake' }
    $as = Get-MethodBodyIn 'class PartyCharacterAssign' 'internal static void AfterAssign(Node screen, NCharacterSelectButton charSelectButton)'
    if ($as -notmatch 'CancelRowShakes') { throw '指派后没有立刻停抖动' }
    if ($as -notmatch 'RequestRowRelayoutFromScreen') { throw '指派后没有重排' }
    $a = Get-MethodBodyIn 'class LocalPartyRowAddedTracePatch' 'private static void Postfix(NRemoteLobbyPlayerContainer __instance, StartRunLobbyPlayer player)'
    if ($a -notmatch 'RequestRowRelayout') { throw '新行加进来后没有重排' }
    'CancelShake + 延后一帧 QueueSort + 增行/指派两处触发 ✔'
}

Check '卡牌投影：其他队员的手牌缩成小牌贴在头像条下' {
    # 照抄工坊 ShowPlayerHandCards（反编译 _decompile\mods\ShowPlayerHandCards，
    # 说明 docs\REF-TEAMMATE-VIEW.md B 节）：NCard.Create + 缩放 + 鼠标穿透 + 内容变了才重建。
    if ($text -notmatch 'class PartyHandProjection') { throw '缺卡牌投影（PartyHandProjection）' }
    $s = Get-MethodBody 'internal static void Sync(RunState? runState)'
    if ($s -notmatch 'IsInProgress') { throw '没有限定"只在战斗里显示"' }
    if ($s -notmatch 'LocalContext\.NetId') { throw '没有跳过当前操控者（投影的是"别人"的手牌）' }
    if ($s -notmatch 'VisibleCell') { throw '没有按可见头像格定位' }
    $r = Get-MethodBody 'private static void Refresh(Strip strip'
    if ($r -notmatch 'NCard\.Create') { throw '没有用原版 NCard 画小牌' }
    if ($r -notmatch 'CardScale|Vector2\.One \*') { throw '没有缩放（会按原尺寸铺满屏幕）' }
    if ($r -notmatch 'MouseFilter') { throw '没有设鼠标穿透（点它会被当成出牌）' }
    if ($r -notmatch 'UpdateVisuals') { throw '没有走原版 UpdateVisuals(PileType.Hand)' }
    if ($r -notmatch 'if \(\w+ == strip\.Key\)') { throw '没有"内容没变就不重建"' }
    $k = Get-MethodBody 'private static string KeyOf'
    if ($k -notmatch 'IsUpgraded') { throw '指纹没带升级状态（升级后不刷新）' }
    $p = Get-MethodBody 'private static void Poll'
    if ($p -notmatch 'PartyHandProjection\.Sync') { throw 'Poll 没有驱动投影' }
    $z = Get-MethodBody 'public static void ResetTransientFlowState'
    if ($z -notmatch 'PartyHandProjection\.Reset') { throw '退局没有清掉投影节点' }
    'NCard.Create + 0.22 缩放 + 穿透 + 指纹比对 ✔'
}

Check '宝箱：走原版投票流程，只按人换"本机是谁"' {
    # 用户定的方针（docs\PLAN-VANILLA-FLOW.md）：整局游戏都按"多个本地客户端"跑原版状态机，
    # 我们只做"换本机身份 + 决策完交给下一个人"。旧实现自己维护轮次/自己调 OnPicked，
    # 一旦某回合没走到 AwardRelics，_currentRelics 就留脏，下一间宝箱 BeginRelicPicking 直接抛。
    if ($text -match 'BuildOrder|AssignedRelics|ShowCurrentChooser') { throw '旧的"自己排轮次"实现还在' }
    if ($text -match 'class PickLocalPartyTreasurePatch') { throw '仍在拦截 PickRelicLocally（等于绕开原版投票）' }
    # ① 不许原版替我们的队员随机投票
    $d = Get-MethodBodyIn 'class SkipDummyTreasureVotesPatch' 'internal static bool Prefix()'
    if ($d -notmatch 'PartyController\.Active') { throw 'VoteForDummyPlayers 没有被挡住（队员会被随机投票，轮不到本人）' }
    # ② 一个人投完 → 交给下一位没投的（原版集齐时自己结算，我们不管）
    $h = Get-MethodBodyIn 'class HandOverTreasureVotePatch' 'internal static void Postfix(TreasureRoomRelicSynchronizer __instance'
    if ($h -notmatch 'AfterPicked') { throw 'OnPicked 之后没有交接' }
    $a = Get-MethodBody 'internal static void AfterPicked(TreasureRoomRelicSynchronizer synchronizer'
    if ($a -notmatch 'CurrentRelicsField') { throw '没有先确认原版这一轮还没结算' }
    if ($a -notmatch 'voteReceived') { throw '没有按原版 _votes 找"还没投票"的人' }
    if ($a -notmatch 'LocalPlayerIdField') { throw '没有把"本机"换成下一位队员' }
    if ($a -notmatch 'SwitchTo') { throw '没有把操控权交给下一位队员' }
    if ($a -notmatch 'handing the relic pick over') { throw '没有打点日志' }
    # ③ 进宝箱时本机 = 当前操控者
    $p = Get-MethodBody 'internal static void Prepare(TreasureRoomRelicSynchronizer synchronizer'
    if ($p -notmatch 'CurrentPlayer') { throw 'Prepare 没有指向当前操控者' }
    if ($p -match 'SwitchTo') { throw 'Prepare 在强行切人' }
    'VoteForDummyPlayers 挡住 + 投票后交接 + 结算交给原版 ✔'
}

Check '宝箱：进入前自愈残留的 relic picking session' {
    # 用户日志 03:29：
    #   [ERROR] InvalidOperationException: Attempted to start new relic picking session while one was already occurring!
    #      at TreasureRoomRelicSynchronizer.BeginRelicPicking_Patch4 → TreasureRoom.EnterInternal
    # 原版只在 CurrentRelics != null 时抛；也只有 EndRelicVoting/CompleteWithNoRelics 会清空。
    if ($text -notmatch 'ClearStaleSession') { throw '没有自愈入口' }
    $p = Get-MethodBodyIn 'class BeginLocalPartyTreasurePatch' 'internal static void Prefix(TreasureRoomRelicSynchronizer __instance'
    if ($p -notmatch 'ClearStaleSession') { throw 'BeginRelicPicking 之前没有清残留（下一间宝箱会直接抛）' }
    $c = Get-MethodBody 'internal static void ClearStaleSession(TreasureRoomRelicSynchronizer synchronizer'
    if ($c -notmatch 'CurrentRelicsField') { throw '没有按 _currentRelics 判断是否有残留 session' }
    if ($text -notmatch '"_currentRelics"') { throw '反射字段名不是 _currentRelics（改名后这里会静默失效）' }
    if ($c -notmatch 'EndVotingMethod') { throw '没有走原版 EndRelicVoting 清理' }
    if ($text -notmatch '"EndRelicVoting"') { throw '反射方法名不是 EndRelicVoting（改名后这里会静默失效）' }
    if ($c -notmatch 'cleared a relic picking session') { throw '没有打点日志（下次出现时无从确认是否自愈过）' }
    'Enter 前：CurrentRelics != null → EndRelicVoting（原版清理口）✔'
}

Check '事件：每人自己做决策，共享事件走原版投票' {
    # 用户方针（docs\PLAN-VANILLA-FLOW.md）：每个队员都是独立本地客户端，只自动"交给下一个人"。
    # 旧实现把队长的选择串行套给全队（ApplyChoiceSequentially），把共享事件的投票语义也掐掉了。
    if ($text -match 'ApplyChoiceSequentially') { throw '旧的"队长选择套给全队"实现还在' }
    if ($text -match 'SuspendRoomUpdates|RestoreRoomUpdates') { throw '旧的"冻结房间再批量套用"实现还在' }
    # 共享事件：前缀直接放回原版（它自己会等所有人的票），另挂 postfix 只做交接
    $p = Get-MethodBodyIn 'class LeaderEventChoicePatch' 'private static bool Prefix(EventSynchronizer __instance, int index'
    if ($p -notmatch 'IsShared') { throw '没有区分共享/非共享事件' }
    if ($p -notmatch 'return true') { throw '共享事件没有交回原版投票' }
    if ($p -notmatch 'BeginIndependentChoice') { throw '非共享事件没有走"每人各自决策"' }
    if ($text -notmatch 'class LocalPartySharedEventVotePatch') { throw '缺共享事件的投票交接补丁' }
    $a = Get-MethodBody 'internal static void AfterSharedVote(EventSynchronizer synchronizer'
    if ($a -notmatch 'PlayerVotesField') { throw '没有按原版 _playerVotes 找"还没投票"的人' }
    if ($a -notmatch 'EventSynchronizerLocalPlayerIdField') { throw '没有把"本机"换成下一位队员' }
    if ($a -notmatch 'SwitchTo') { throw '没有把操控权交给下一位队员' }
    # 切人时要把房间换成新操控者自己那一份事件
    $s = Get-MethodBody 'internal static void ShowEventFor(Player player'
    if ($s -notmatch 'GetEventForPlayer') { throw '没有取新操控者自己的事件' }
    if ($s -notmatch 'RebindIndependentRoom') { throw '没有就地重绑房间（标题/描述/选项/信号）' }
    if ($s -notmatch '_choiceSequenceInProgress') { throw '没挡住"正在进行的一串决策"（会插队打断）' }
    $f = Get-MethodBodyIn 'class PartyScreenFlow' 'internal static void OnLocalPlayerChanged(Player'
    if ($f -notmatch 'ShowEventFor') { throw '切人时没有换事件界面' }
    if ($f -notmatch 'CloseCapstoneScreen') { throw '切人时没有收起别人的看牌界面（牌库/牌堆仍是上一个人的）' }
    $c = Get-MethodBody 'private static void CloseCapstoneScreen'
    if ($c -notmatch 'NCapstoneContainer') { throw '没有走原版 capstone 容器（自己摆可见性会和原版分叉）' }
    if ($c -notmatch 'InUse') { throw '没有先看有没有开着的看牌界面' }
    if ($c -notmatch '\.Close\(\)') { throw '没有调用原版 Close()' }
    '非共享→各自决策；共享→原版投票 + 只做交接；切人→换自己那份事件 ✔'
}

Check '结束回合：全员结束才轮到敌人（挂在私有重载上）' {
    # 原版 private AllPlayersReadyToEndTurn(CombatTurnState) 在"假联机"分支里直接 return true，
    # 也就是谁按结束回合谁就能把全队带进敌人回合。旧的补丁挂的是 public 无参重载，
    # 而内部调用点走的全是私有重载 —— 等于没生效。
    if ($text -notmatch 'class LocalPartyEndTurnGatePatch') { throw '缺 EndTurn 门的补丁类' }
    if ($text -notmatch 'TargetMethod') { throw '没有用 TargetMethod 指向私有重载' }
    if ($text -notmatch 'AllPlayersReadyToEndTurn') { throw '没有按名字找私有重载' }
    if ($text -notmatch '_turnState') { throw '没有从 _turnState 取当前回合状态（私有参数类型是 internal，拿不到）' }
    $p = Get-MethodBody 'internal static bool Prefix(CombatManager __instance, ref bool __result'
    if ($p -notmatch 'IsPlayerReadyToEndTurn') { throw '没有按"每个人都结束了"判定' }
    # 反编译会把枚举折成立面值：CombatSide.Player == 1 → (int)val.CurrentSide == 1
    if ($p -notmatch 'CombatSide\.Player|CurrentSide == 1') { throw '没有限定玩家侧' }
    if ($p -notmatch 'IsDead') { throw '没把已死亡的队员算作结束（会永远等下去）' }
    '私有重载 → 全员结束 + 玩家侧 ✔'
}

Check '每个 [HarmonyPrefix]/[HarmonyPostfix] 所在类都带 [HarmonyPatch]' {
    # 为什么单独查这一条：Harmony 的 PatchAll() 只挂**带 [HarmonyPatch] 的类**，
    # 缺了特性它不报错、不告警，直接跳过 —— 代码全对也一次都不执行。
    # v0.23.0 就是漏了这个特性，"事件逐人决策"整段失效（用户看到的：
    # 赐福里 P1 选完遗物根本没转到 P2；日志里也没有任何异常可查）。
    # 做法：从反编译文本里逐个补丁属性往前找最近的 class 声明，看它上方有没有 [HarmonyPatch。
    $bad = New-Object System.Collections.Generic.List[string]
    $total = 0
    foreach ($m in [regex]::Matches($text, '\[Harmony(Prefix|Postfix)\b')) {
        $total++
        $cls = $text.LastIndexOf('class ', $m.Index)
        if ($cls -lt 0) { continue }
        $head = $text.Substring([Math]::Max(0, $cls - 400), [Math]::Min(400, $cls))
        if ($head -notmatch '\[HarmonyPatch') {
            $line = ($text.Substring($cls, [Math]::Min(140, $text.Length - $cls)) -split "`n")[0]
            $name = ($line -split '\s+')[-1].Trim()
            if (-not $bad.Contains($name)) { $bad.Add($name) }
        }
    }
    if ($bad.Count -gt 0) { throw ("这些类有 Prefix/Postfix 却没有 [HarmonyPatch]（PatchAll 会静默跳过）：" + ($bad -join ', ')) }
    "$total 处补丁属性，所属类全部带 [HarmonyPatch] ✔"
}

Check '事件逐人决策的补丁类真的挂在 EventSynchronizer.ChooseLocalOption' {
    $i = $text.IndexOf('class LeaderEventChoicePatch')
    if ($i -lt 0) { throw '找不到 LeaderEventChoicePatch' }
    $head = $text.Substring([Math]::Max(0, $i - 400), [Math]::Min(400, $i))
    if ($head -notmatch 'HarmonyPatch\(typeof\(EventSynchronizer\), "ChooseLocalOption"\)') {
        throw '类上没有 [HarmonyPatch(typeof(EventSynchronizer), "ChooseLocalOption")] —— 整个类不会被执行'
    }
    'LeaderEventChoicePatch → ChooseLocalOption ✔'
}

Check '离房闸门：RunManager.Proceed 前拦"别的队员还没做完"' {
    # 原版靠地图投票（要全员投票才 MoveToMapCoord）把队伍卡在房间里；
    # 本模组按用户要求让地图节点不等待票数，所以这条语义补在"离开房间"这一步。
    if ($text -notmatch 'class PartyRoomExitGatePatch') { throw '缺离房闸门补丁类' }
    $i = $text.IndexOf('class PartyRoomExitGatePatch')
    $head = $text.Substring([Math]::Max(0, $i - 300), [Math]::Min(300, $i))
    if ($head -notmatch 'HarmonyPatch\(typeof\(RunManager\), "Proceed"\)') { throw '没有挂在 RunManager.Proceed 上' }
    $g = Get-MethodBodyIn 'class PartyRoomExitGatePatch' 'private static bool Prefix()'
    if ($g -notmatch 'AllowRoomExit') { throw 'Prefix 没有走 AllowRoomExit 判定' }
    $a = Get-MethodBody 'internal static bool AllowRoomExit(string source)'
    if ($a -notmatch 'LocalContext\.NetId') { throw '没有按"当前操控者"排除（会把自己锁在房间里）' }
    if ($a -notmatch 'IsDead') { throw '没跳过已死亡的队员（死人永远做不完 → 卡死）' }
    if ($a -notmatch 'SwitchTo') { throw '没有把操控权交给还没做完的队员' }
    if ($a -match 'return false;\s*\}\s*catch') { throw '切人失败也拦着不放行（会卡死）' }
    $h = Get-MethodBody 'private static bool HasUnmadeRoomDecision(RunState runState, Player player)'
    if ($h -notmatch 'GetEventForPlayer') { throw '没有取这位队员自己那一份事件' }
    if ($h -notmatch 'IsFinished') { throw '没有按"事件是否结束"判定' }
    if ($h -match 'RestSite') { throw '火堆不该在这里拦（原版允许跳过剩余选项，拦了会把人关住）' }
    'Proceed 前：别的队员事件没结束 → 先交操控权、不放行 ✔'
}

Check '自动接手挂在 RunManager.Launch 之后（同步器已建好），不在 CreateForNewRun 里' {
    # 用户日志（v0.23.0，04:31）：
    #   [LocalParty] Auto-advance hooked: rest=False, events=False, treasure=False.
    # 原因是 ArmForRun 在 RunState.CreateForNewRun 内部跑，那时 InitializeShared/InitializeRunLobby
    # 还没执行，三个同步器全是 null —— 订阅等于没订，事件/火堆/宝箱一个都不会自动接手。
    $s = Get-MethodBody 'public static void SetRun(RunState state, bool active)'
    if ($s -notmatch 'PartyAutoAdvance\.Hook') { throw 'SetRun（Launch 之后）没有挂自动接手' }
    $arm = Get-MethodBody 'public static void ArmForRun(IReadOnlyList<Player> players)'
    if ($arm -match 'PartyAutoAdvance\.Hook') { throw 'ArmForRun 里仍在挂（那时同步器还没创建 → 三个 null）' }
    'Hook 点 = SetRun（Launch 之后）✔'
}

Check '自动接手：同步器还没建好时不谎报"已挂上"，启动自检真去查补丁' {
    $h = Get-MethodBody 'internal static void Hook(RunManager'
    if ($h -notmatch 'do not exist yet') { throw '同步器全为 null 时没有"待会再挂"的分支（会打出一条骗人的 hooked 日志）' }
    if ($h -notmatch 'Auto-advance hooked') { throw '挂上时没有打点日志' }
    if ($h -notmatch 'AfterPlayerOptionChosen') { throw '没订阅火堆的 AfterPlayerOptionChosen' }
    if ($h -notmatch 'PlayerVoteChanged') { throw '没订阅事件的 PlayerVoteChanged' }
    if ($h -notmatch 'VotesChanged') { throw '没订阅宝箱的 VotesChanged' }
    $m = Get-MethodBodyIn 'class ModEntry' 'private static void LogPatchSelfCheck(Harmony harmony)'
    if ($m -notmatch 'GetPatchedMethods') { throw '没有统计已挂载的方法数' }
    if ($m -notmatch 'ChooseLocalOption') { throw '没有专项检查事件补丁（这类静默失效只会在游戏里表现为"没反应"）' }
    $r = Get-MethodBodyIn 'class ModEntry' 'private static void ReportPatched('
    if ($r -notmatch 'GetPatchInfo') { throw '没有用 Harmony.GetPatchInfo 确认是否真的挂上' }
    if ($r -notmatch 'OnePersonManyCharacters') { throw '没有核对 owner 是不是本模组' }
    'Hook 空挂有告警 + 启动自检 ChooseLocalOption/Proceed ✔'
}

Check '卡牌投影横向夹进视口（用户实测压在屏幕左边缘外）' {
    # 用户 04:53：「卡牌投影再往右点，目前超过屏幕外了」+ 追问确认：冲出的是**左边**。
    # 起点是"可见头像格 X + 6"，头像格可以贴到 0 甚至负数，于是第一张牌被切在屏幕外。
    if ($text -notmatch 'ClampStartX') { throw '没有横向夹取（ClampStartX）' }
    $c = Get-MethodBody 'private static float ClampStartX(float desired, float viewportWidth, float stripWidth)'
    if ($c -notmatch 'Math\.Min|Math\.Max') { throw '没有做 min/max 夹取' }
    if ($c -notmatch 'viewportWidth') { throw '没有用视口宽度算边界' }
    if ($c -notmatch 'Hand projection: x') { throw '没有打点日志（夹了多少无从确认）' }
    $s = Get-MethodBody 'internal static void Sync(RunState? runState)'
    if ($s -notmatch 'ClampStartX') { throw 'Sync 里没有应用夹取' }
    if ($s -notmatch 'StripWidth') { throw '没有按每条投影自己的牌数算宽度（手牌多少宽度不同）' }
    # 反编译会把 const 折叠成字面量：MaxCardsShown=10 / 250f*0.38+14=109f / -14f
    $w = Get-MethodBody 'private static float StripWidth(int cards)'
    if ($w -notmatch 'Math\.Min\(cards, 10\)') { throw '没有按 MaxCardsShown 截断' }
    if ($w -notmatch '109f') { throw '牌宽/间距跟 Refresh 里不是同一套常量' }
    # v0.23.3：横向起点改成"左上角人物头像的左边缘 + 右移量"
    if ($s -notmatch 'AnchorLeft') { throw 'Sync 没有用 AnchorLeft（对齐头像左边缘）' }
    # 用户 06:15：X 只做对齐，Y = "屏幕中心线"与"人物头像"的中间值
    # 反编译形态：float num3 = 头像.GlobalPosition.Y + 头像.Size.Y * 0.5f;  float num4 = (size.Y * 0.5f + num3) * 0.5f;
    if ($s -notmatch 'GlobalPosition\.Y \+ .*Size\.Y \* 0\.5f') { throw 'Y 没有取"人物头像"的中点' }
    if ($s -notmatch '\.Y \* 0\.5f \+ \w+\) \* 0\.5f') { throw 'Y 不是"屏幕中心线"与头像的中间值（只写了其中一项）' }
    $a = Get-MethodBody 'private static float AnchorLeft(Control? portrait)'
    if ($a -notmatch 'GlobalPosition\.X') { throw 'AnchorLeft 没有用头像的左边缘' }
    if ($s -notmatch 'TopBarPortrait') { throw 'Sync 没有取顶栏头像' }
    $tp = Get-MethodBody 'private static Control? TopBarPortrait()'
    if ($tp -notmatch 'Portrait') { throw '没有读顶栏的 Portrait' }
    if ($a -notmatch 'VisibleCell') { throw '没有"拿不到头像就退回头像格"的兜底' }
    '左边缘对齐 + Y 取中心线与头像中值 + 右侧夹取 + 每条独立宽度 ✔'
}

Check '宝箱图标：交接前清掉原版"本地预判票"（否则全队图标贴同一件遗物）' {
    # 原版 GetPlayerVote(player)：player == LocalPlayer && _predictedVote != null → 返回预判票。
    # 我们交接时把 LocalPlayer 换成下一位队员，预判票就冒充成他的票 →
    # 界面表现（用户 04:53 截图）：队长选完，这件遗物右下角出现**所有**队员的图标；
    # 等他们各自选完，图标才走回自己那件。真票已由 OnPicked 记进 _votes，交接时清掉即可。
    if ($text -notmatch '"_predictedVote"') { throw '没有按字段名 _predictedVote 反射（改名后这里会静默失效）' }
    if ($text -notmatch 'ClearPredictedVote') { throw '没有清理入口' }
    $a = Get-MethodBody 'internal static void AfterPicked(TreasureRoomRelicSynchronizer synchronizer)'
    if ($a -notmatch 'ClearPredictedVote') { throw '交接时没有清预判票' }
    $clearIdx = $a.IndexOf('ClearPredictedVote')
    $setIdx = $a.IndexOf('LocalPlayerIdField')
    if ($setIdx -ge 0 -and $clearIdx -gt $setIdx) { throw '清理发生在改 LocalPlayer 之后（顺序反了，图标仍会算到别人头上）' }
    $p = Get-MethodBody 'internal static void Prepare(TreasureRoomRelicSynchronizer synchronizer)'
    if ($p -notmatch 'ClearPredictedVote') { throw '进宝箱时没有清残留的预判票' }
    '交接顺序 = 先清 _predictedVote → 再改本机 → 再切人 ✔'
}

Check '选人界面：指派后把「谁选了这张卡」的图标同步回真值（不再"房主跟选"）' {
    # 用户 04:53：「新加入的玩家进行选人时，角色下方总是显示当前选择这名角色为 2 人」+ 两张对比图
    # （金色 = 本机 App 选，蓝色 = 别人）。原版 RefreshPlayerIcons 用 _isSelected 计数，
    # 而 _isSelected 只由 Select()/Deselect() 改、从不回读 lobby。
    # 我们借用原版 SelectCharacter 改本机再改回，数据对了但那张卡的 _isSelected 还是 true → 多画一个金色图标。
    if ($text -notmatch 'class LocalPartyCharacterIcons') { throw '缺同步类' }
    if ($text -notmatch 'SyncSelection') { throw '缺 SyncSelection 入口' }
    $assign = Get-MethodBodyIn 'class PartyCharacterAssign' 'internal static void AfterAssign(Node screen, NCharacterSelectButton charSelectButton)'
    if ($assign -notmatch 'SyncSelection') { throw '指派之后没有同步图标' }
    if ($assign.IndexOf('SyncSelection') -lt $assign.IndexOf('ChangeCharacter')) { throw '同步发生在恢复本机职业之前（图标仍按旧状态画）' }
    $sync = Get-MethodBody 'internal static void SyncSelection(Node? screen, StartRunLobby lobby)'
    if ($sync -notmatch 'IsSelected') { throw '没有按按钮自己的 IsSelected 判断' }
    if ($sync -notmatch 'SelectedField\.SetValue') { throw '没有写回 _isSelected 字段（只改 lobby 数据不会重画图标）' }
    if ($text -notmatch '"_isSelected"') { throw '反射字段名不是 _isSelected（改名后这里会静默失效）' }
    if ($sync -notmatch 'RefreshState') { throw '没有让原版自己重画（RefreshState → RefreshPlayerIcons）' }
    if ($sync -match '\.Select\(\)') { throw '调用了 Select()（会再跑一遍 SelectCharacter，指派目标又会被改掉）' }
    if ($sync -notmatch 'corrected the') { throw '没有打点日志' }
    '按 lobby 真值校正 _isSelected → RefreshState ✔'
}

Check '切人撞上出牌/选牌：UI 重绑改成延后补做，不再丢掉（日志里的"卡牌自动化延续失败"）' {
    # 用户 05:17 日志：[WARN] [LocalParty] Ignored party switch while a card play/selection is active.
    # 人已经切了（LocalContext 改完），但 Rebind 整块 return → 能量球/结束回合按钮/牌堆还挂在原来那位身上。
    # 用户明确要求"随时可切、状态只是暂停"，所以切人不能丢：改成记下来，等这一手结束由轮询补上。
    if ($text -match 'Ignored party switch') { throw '旧的"直接丢弃"还在' }
    $r = Get-MethodBody 'public static void Rebind(NCombatUi ui, CombatState state, Player player)'
    if ($r -notmatch '_rebindPending') { throw '没有记下待补的重绑' }
    if ($r -notmatch 'deferred') { throw '没有打点日志' }
    if ($r -notmatch 'InCardPlay') { throw '没有保留出牌中的判断' }
    $t = Get-MethodBody 'public static void RetryPendingRebind()'
    if ($t -notmatch '_rebindPending') { throw '补做入口没有判断待办' }
    if ($t -notmatch 'InCardPlay') { throw '补做时没有继续等出牌结束' }
    if ($t -notmatch 'Rebind\(') { throw '补做没有真正调用 Rebind（等于没补）' }
    if ($t -notmatch 'LocalContext\.NetId') { throw '补做没有按"当前操控者"重绑' }
    $p = Get-MethodBody 'private static void Poll'
    if ($p -notmatch 'RetryPendingRebind') { throw 'Poll 没有驱动补做' }
    $rb = Get-MethodBodyIn 'class CombatUiRebinder' 'internal static void ResetBinding()'
    if ($rb -notmatch '_rebindPending') { throw '退局没有清掉待办（会带进下一局）' }
    '出牌中 → 记待办；结束 → 轮询补重绑 ✔'
}

Check '升幕/奖励的防互弹闭环仍在（自动换人 + 防重入 + 已完成不参与轮换）' {
    # 05:30 日志：升幕时 1→2→1→2→1 连跳四次，界面被反复重建，最后卡在 BOSS 房间。
    # 闭环 = (a) RewardCollectedFrom/IsComplete → 自动切人  ×  (b) 切人 → 弹界面 → 隐藏已领 → RewardCollectedFrom。
    # 用户 06:05 要求保留 v0.23.5 的 (a)，所以必须同时守住另外两处，否则又会互弹：
    if ($text -notmatch '_advancing') { throw '防重入没了：自动换人 + ShowPendingFor 会重新构成闭环' }
    $ps = Get-MethodBody 'internal static RewardsSet? PendingSetFor(Player player)'
    $t = Get-MethodBody 'internal static bool TryAdvanceToNextMember('
    if ($t -notmatch 'finally') { throw '防重入标记没有在 finally 里复位' }
    if ($t -notmatch 'return true') { throw '成功换人时没有返回 true（原版会继续退出房间）' }
    if ($t -notmatch 'MarkConfirmed') { throw '按「继续」时没有记账（下一位永远看不到"他已确认"）' }
    if ($ps -notmatch 'IsConfirmed') { throw '已按过继续的那份又参与轮换了（两边会互弹）' }
    # 2026-12-02：原版 BeforeLeavingRoom 只结算 LocalPlayer 那一份，切过人以后其他人的 set
    # 会一直挂在栈上（RewardsSet.Offer 的 await 不完成 = 卡住），并跑到下一个房间弹出来。
    if ($text -notmatch 'class PartyRewardsRoomExitPatch') { throw '缺"退房结算所有队员奖励栈"的补丁（残留会带到下一个房间）' }
    $cl = Get-MethodBody 'internal static int CloseSets('
    if ($cl -notmatch 'SkipTopMethod') { throw '结算没有调用原版 SkipRewardsSetOnStackTopForPlayer（会留下不完成的 await）' }
    if ($cl -notmatch 'includeUnconfirmed') { throw '退房（含未确认）与"全员已确认"没有分开' }
    '自动换人保留 + 防重入 + 确认记账 + 退房清栈 ✔'
}

Check '选人界面：成员行按真实高度重排（不再"房主与另一位重叠"）' {
    # 用户 05:52：「添加新玩家后立刻切换角色，左上角房主的图标与名字和另一位重叠」。
    # 日志取证（v0.23.6 会话）：`row(id=1, y=52, h=68)` 与 `row(id=2, y=72, h=68)` —— 间距 20px、重叠 48px。
    # 原因：行高是异步量出来的（立绘/Spine 后到），容器在行还只有 0 高时就把下一行排好了。
    if ($text -notmatch 'RequestRowRelayout') { throw '没有重排入口' }
    $r = Get-MethodBody 'internal static void RequestRowRelayout(Node? list, string reason)'
    if ($r -notmatch 'QueueSort') { throw '没有调原版容器自己的 QueueSort（手工摆位置会和原版分叉）' }
    if ($r -notmatch 'CallDeferred') { throw '没有推到下一帧（同一帧里行还没量出高度，排了也白排）' }
    if ($r -notmatch 'relayout after') { throw '没有打点日志（排没排开无法验证）' }
    $a = Get-MethodBodyIn 'class LocalPartyRowAddedTracePatch' 'private static void Postfix(NRemoteLobbyPlayerContainer __instance, StartRunLobbyPlayer player)'
    if ($a -notmatch 'RequestRowRelayout') { throw '新行加进来后没有重排' }
    $as = Get-MethodBodyIn 'class PartyCharacterAssign' 'internal static void AfterAssign(Node screen, NCharacterSelectButton charSelectButton)'
    if ($as -notmatch 'RequestRowRelayoutFromScreen') { throw '指派职业后没有重排（行高会变）' }
    'QueueSort 延后一帧 + 增行/指派两处触发 + 打点 ✔'
}


Check '卡牌投影：位置/可见性只在变化时才写（否则每 33ms 重算整条投影）' {
    # 用户 06:22 日志里的帧耗实测（探针已按用户要求移除，结论保留）：
    #   Perf: poll 16.22ms (desync 0.02 / hand-guard 0.01 / projection 16.19)
    # —— 占用全部来自投影。原因是每拍都无条件写 GlobalPosition / Visible：
    # 写一次 = 整条投影的 transform 通知 + 底下最多 10 张 NCard 跟着重算。
    # 现在只在真的变了才写（0.5px 容差）。
    $s = Get-MethodBody 'internal static void Sync(RunState? runState)'
    if ($s -notmatch 'LastPosition') { throw '没有缓存上次位置（每拍照写）' }
    if ($s -notmatch 'LengthSquared') { throw '没有做变化判断' }
    if ($s -notmatch 'HasPosition') { throw '首次没有无条件写一次（会停在 0,0）' }
    if ($text -match '_rebuilds|Perf: poll') { throw '帧耗探针还在（用户要求移除）' }
    '位置/可见性变化才写 + 探针已移除 ✔'
}

Check '清单版本合法且 dist 副本一致' {
    $manifest = Join-Path $Root 'mod\OnePersonManyCharacters.json'
    if (-not (Test-Path $manifest)) { throw "找不到 $manifest" }
    $m = Get-Content $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
    # 不写死版本号（写死会让每次 bump 都要改断言）：只要求形如 v0.x.y
    if ($m.version -notmatch '^v?\d+\.\d+\.\d+$') { throw "清单版本格式不对：$($m.version)" }
    $staged = Join-Path $Root 'dist\OnePersonManyCharacters\mod_manifest.json'
    if (Test-Path $staged) {
        $s = Get-Content $staged -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($s.version -ne $m.version) { throw "dist 里的清单版本 $($s.version) 与源 $($m.version) 不一致（没重新组装）" }
    }
    "manifest=$($m.version) ✔"
}

Write-Output ''
if ($fails -gt 0) { Write-Output "失败 $fails 项"; exit 1 }
Write-Output '全部通过'
exit 0
