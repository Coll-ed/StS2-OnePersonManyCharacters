using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
/// 奖励界面**只在一个时刻换人**：按「继续」的那一刻（用户 05:40 定的规则）。
///
/// 原版在这里退出房间（<c>RunManager.ProceedFromTerminalRewardsScreen</c>）；
/// 一个人控 N 个角色时，退房之前还有队员没领奖励的话，先把人切过去（<see cref="PartyRewardsFlow"/>），
/// 全员都按过「继续」才放给原版。
///
/// 为什么不再"一领完就自动切"（v0.23.6 删掉 <c>LocalPartyRewardsAutoAdvancePatch</c>）：
/// 那个 postfix 挂在 <c>NRewardsScreen.RewardCollectedFrom</c> 的 <c>IsComplete</c> 上，
/// 而 <c>PartyRewardsFlow.ShowPendingFor → HideAlreadyTaken</c> 会对着已经领过的奖励再调一次
/// <c>RewardCollectedFrom</c> —— 于是"切人 → 弹出界面 → 隐藏已领 → IsComplete → 再切人"成了闭环，
/// 用户 05:30 在升幕时看到的 P1↔P2 连跳四次就是它；而且界面被反复重建，人根本没机会按「继续」，
/// 最终卡在 BOSS 房间出不了幕。
/// 现在换人只由「继续」触发：点之前界面上的一切由玩家自己决定，点之后才轮到下一位。
/// </summary>
[HarmonyPatch(typeof(RunManager), "ProceedFromTerminalRewardsScreen")]
internal static class LocalPartyRewardsProceedPatch
{
	[HarmonyPrefix]
	private static bool Prefix()
	{
		return !PartyRewardsFlow.TryAdvanceToNextMember("proceed button");
	}
}

