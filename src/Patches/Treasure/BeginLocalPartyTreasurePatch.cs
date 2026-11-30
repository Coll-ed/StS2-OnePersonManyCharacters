using MegaCrit.Sts2.Core.Multiplayer.Game;

namespace OnePersonManyCharacters;

internal static class BeginLocalPartyTreasurePatch
{
	internal static void Prefix(TreasureRoomRelicSynchronizer __instance)
	{
		// 用户日志（2026-11-30 03:29）：
		//   [ERROR] InvalidOperationException: Attempted to start new relic picking session while one was already occurring!
		//      at TreasureRoomRelicSynchronizer.BeginRelicPicking_Patch4
		//      at TreasureRoom.EnterInternal
		// 原版 BeginRelicPicking 只在 CurrentRelics != null 时抛（只有 EndRelicVoting/CompleteWithNoRelics 会清空）。
		// 走原版流程以后正常不会残留；这条自愈只为"玩家中途离开宝箱"这种情况，别让后面所有宝箱都打死。
		LocalPartyTreasureCoordinator.ClearStaleSession(__instance);
		LocalPartyTreasureCoordinator.Prepare(__instance);
	}

	internal static void Postfix(TreasureRoomRelicSynchronizer __instance)
	{
		LocalPartyTreasureCoordinator.Begin(__instance);
	}
}

/// <summary>
/// 原版 <c>VoteForDummyPlayers</c>：给"通过 bootstrapper 加进来的假玩家"随机投票，方便单人测试。
/// 我们的队员不是假玩家 —— 每人要自己挑，否则轮不到本人、session 也会立刻结算。
/// </summary>
internal static class SkipDummyTreasureVotesPatch
{
	internal static bool Prefix()
	{
		return !PartyController.Active;
	}
}

/// <summary>
/// 原版 <c>OnPicked</c> 记完一票后：还没集齐就把操控权交给下一位还没投票的队员（原版会在集齐时自己结算）。
/// </summary>
internal static class HandOverTreasureVotePatch
{
	internal static void Postfix(TreasureRoomRelicSynchronizer __instance)
	{
		LocalPartyTreasureCoordinator.AfterPicked(__instance);
	}
}
