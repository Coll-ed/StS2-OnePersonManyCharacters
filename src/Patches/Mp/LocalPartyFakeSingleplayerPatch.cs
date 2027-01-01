using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
///     本地小队兜底：把"**没有真 peer 的 ENet 房**"在 RunManager 初始化完成后伪装成单机。
///
/// ## 为什么需要（2026-11-30 实测：4 人恐惧局黑屏冻结）
/// 从「多人房（我们挂钩的 ENet 本地房）→ 选人界面加人 → 开始游戏」这条路开出来的局，
/// 网络类型是 <c>NetGameType.Host</c>，而 2..N 号队员是**本地假玩家**（没有网络连接）。
/// 原版进战斗前会做战斗状态同步：
/// <code>
///   CombatStateSynchronizer.StartSync()   → "Broadcasting combat sync message to all peers"
///   CombatStateSynchronizer.WaitForSync() → "Waiting to receive all sync messages from all clients"
///     ↑ CheckSyncCompleted 要求 _runLobby.PlayerIds **每一个人**都回过 SyncPlayerDataMessage
/// </code>
/// 假玩家永远不会回包 ⇒ 这个 Task 永不完成 ⇒ 进战斗时黑屏冻结（日志特征就是上面两行之后再无输出）。
/// 同理，奖励/宝箱/幕间那些"等所有玩家"的同步也会挂。
///
/// ## 做法
/// 局内把 <c>NetHostGameService.Type</c> 报成 <c>Singleplayer</c>。原版所有相关分支读的都是这个属性：
/// <list type="bullet">
///   <item><c>RunManager.IsSingleplayerOrFakeMultiplayer</c>（本属性就是 <c>NetService.Type == Singleplayer</c>）</item>
///   <item><c>CombatStateSynchronizer.StartSync / WaitForSync / CheckSyncCompleted</c></item>
///   <item>奖励、宝箱投票、屏幕状态同步等一票"等所有玩家"的逻辑</item>
/// </list>
/// 于是这些等待全部走单机分支，而"一个玩家操控多个角色"本来就是这么设计的
/// （主菜单 → 单人小队 → 单机开局那条路本来就是 <c>Singleplayer</c>，所以那条路从来不会卡）。
///
/// ## 判定（三条同时成立才动手，绝不碰真联机）
/// <list type="number">
///   <item>是 <see cref="NetHostGameService" />，且 <c>Platform == None</c>（= 我们开的 ENet 本地房，不是 Steam 房）</item>
///   <item>本次进程的本地小队会话标记仍在（不依赖会提前清空的大厅 UI/IsLocalRoom）</item>
///   <item><c>RunManager.IsInProgress</c>、<c>RunLobby != null</c> 且本地小队已经激活 ——
///         初始化 RunLobby 的那次 Type 读取必须返回 Host，否则 RunLobby 会被建空，
///         随后 StartSync 走多人分支时 _runLobby==null 直接崩溃（2026-12-29 实机日志）。</item>
///   <item><c>ConnectedPeers.Count == 0</c> —— 有真人连进来就立刻退回 Host，真联机不受影响</item>
/// </list>
/// </summary>
[HarmonyPatch(typeof(NetHostGameService), "get_Type")]
internal static class LocalPartyFakeSingleplayerPatch
{
	private static bool _logged;

	[HarmonyPostfix]
	private static void Postfix(NetHostGameService __instance, ref NetGameType __result)
	{
		if (__result != NetGameType.Host) return;

		try
		{
			// 只服务于本模组自己的本地小队房（IsLocalRoom）；原版自己的 ENet 房/联机房一律不碰。
			if (!LocalPartyRoom.IsLocalHostSession || !ReferenceEquals(LocalPartyRoom.OwnedHost, __instance)) return;
			if (__instance.Platform != PlatformType.None) return;
			RunManager? run = RunManager.Instance;
			if (run == null || !run.IsInProgress || !ReferenceEquals(run.NetService, __instance)) return;
			// 关键：RunManager.InitializeRunLobby 先读 NetService.Type 决定是否建 RunLobby，
			// 必须等它建完才允许伪装成 Singleplayer。不能在这里依赖 PartyController.Active：
			// Active 本身又由 IsSingleplayerOrFakeMultiplayer 判定，会形成循环依赖。
			if (run.RunLobby == null) return;
			if (__instance.ConnectedPeers.Count > 0) return;

			__result = NetGameType.Singleplayer;

			// 只打一次：这条日志说明"本地假联机已按单机跑"，方便玩家/我确认补丁生效。
			if (!_logged)
			{
				_logged = true;
				ModLog.Info(
					"Local ENet host is initialized in-run with a valid RunLobby — reporting NetGameType.Singleplayer " +
					"so combat/reward sync does not wait for the fake local members.", 1);
			}
		}
		catch
		{
			// 任何时序/反射问题都不改行为：保持 Host（宁可卡原版，也不要把真联机改坏）。
		}
	}
}
