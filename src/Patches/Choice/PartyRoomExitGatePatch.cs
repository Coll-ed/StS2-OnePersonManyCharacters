using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
/// 离开房间前的"全员决策完成"闸门。
///
/// 原版 <c>RunManager.Proceed()</c> 的注释就是这么写的：
/// "It indicates the player is ready to move to the next room."
/// 事件房 <c>NEventRoom.Proceed</c> / 火堆 <c>NRestSiteRoom.OnProceedButtonReleased</c> /
/// 商店 / 水晶球都从这里出去，是"这一间房结束了"的唯一收口。
///
/// 用户 2026-11-30 反馈：赐福里 P1 选完遗物、点继续，直接开地图进下一个房间，
/// 把 P2 那份赐福整个跳过。原版靠地图投票（要全员投票才移动）把队伍卡在房间里，
/// 而我们按用户要求让地图节点不等待票数 —— 所以这道语义必须在离房这一步补回来：
/// **只要还有别的队员没做完这间房的决定，就不放行，先把操控权交给他。**
///
/// 判定与切人都在 <see cref="PartyAutoAdvance.AllowRoomExit"/> 里；这里只做一件事：拦或放。
/// </summary>
[HarmonyPatch(typeof(RunManager), "Proceed")]
internal static class PartyRoomExitGatePatch
{
	[HarmonyPrefix]
	private static bool Prefix()
	{
		if (PartyController.Active && PartySharedEventAnimationPatch.IsPlaying) return false;
		return PartyRewardsFlow.AllowRoomExit() && PartyAutoAdvance.AllowRoomExit("proceed button");
	}
}
