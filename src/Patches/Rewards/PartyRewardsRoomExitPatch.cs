using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;

namespace OnePersonManyCharacters;

/// <summary>
/// 离开房间前把**每一位队员**的奖励栈都结算掉。
///
/// 原版 <c>RewardsSetSynchronizer.BeforeLeavingRoom</c> 只处理 <c>LocalPlayer</c> 那一份：
/// <c>GetRewardStateForPlayer(LocalPlayer)</c> + 循环他一个人的栈。联机时这是对的（每个客户端管自己），
/// 但本模组是单进程里扮演 N 个玩家，<c>LocalContext.NetId</c> 会随切人变化 ——
/// 于是"P1 是本地玩家时退房"只结算 P1，P2 的 set 永远挂在栈上：
///   · <c>RewardsSet.Offer</c> 里 <c>await task</c> 永不完成（就是"卡住"）；
///   · 下一次切到 P2 时又被 <c>PartyRewardsFlow.ShowPendingFor</c> 当成"待领"弹出来 ——
///     奖励没在原房间结束、跑到新房间结算（用户 2026-12-02 报的那一局）。
///
/// 这里在 prefix 里先把**所有**队员的残留 set 按原版 skip 语义结算（调用的是原版自己的
/// <c>SkipRewardsSetOnStackTopForPlayer</c>，走的还是 SkipRewardsSet → CompleteRewardsSet），
/// 原版方法随后照常结算当前本地玩家那一份（此时栈通常已经空了）。
/// </summary>
[HarmonyPatch(typeof(RewardsSetSynchronizer), "BeforeLeavingRoom")]
internal static class PartyRewardsRoomExitPatch
{
	[HarmonyPrefix]
	private static void Prefix()
	{
		// includeUnconfirmed: true —— 离开房间就是"剩余奖励作废"，和原版对本地玩家的处理一致。
		// skipCurrentPlayer: true —— 当前本地玩家留给原版自己结算（它还会发同步消息 + 触发
		// RewardsSkippedDuringRoomExit，奖励界面靠后者清掉按钮）。
		PartyRewardsFlow.CloseSets("leaving the room", includeUnconfirmed: true, skipCurrentPlayer: true);
	}
}
