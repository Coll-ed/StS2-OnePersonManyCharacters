using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
/// 地图节点不需要等票数：**当前操控的角色就是队长**，他选的节点就是整队要去的节点。
///
/// 原版 <c>MapSelectionSynchronizer.PlayerVotedForMapCoord</c> 要求
/// <c>_votes.All(p =&gt; p.HasValue &amp;&amp; p.mapGenerationCount == MapGenerationCount)</c> 才 MoveToMapCoord，
/// 所以这里把**当前操控者**这一票复制给同队的其他成员（同一帧内补齐，不产生任何等待），
/// 原版随后记录他自己那一票，<c>All(...)</c> 成立 → 立刻移动。
///
/// 队长不是固定的第 0 号：谁在被操控谁就是队长（用户明确要求）。
/// 因此这里既不 <c>SwitchTo</c>、也不改写 <c>LocalContext.NetId</c> —— 动作归属自然就是当前操控者。
/// </summary>
[HarmonyPatch(typeof(MapSelectionSynchronizer), "PlayerVotedForMapCoord")]
internal static class LeaderOnlyMapSelectionPatch
{
	private static bool _replicatingLeaderVote;

	[HarmonyPrefix]
	private static bool Prefix(MapSelectionSynchronizer __instance, ref Player player, MapLocation source, MapVote? destination)
	{
		if (!PartyController.Active || _replicatingLeaderVote)
		{
			return true;
		}
		RunState? runState = PartyController.RunState;
		if (runState == null)
		{
			return true;
		}
		IReadOnlyList<Player> players = runState.Players;
		if (players == null || players.Count <= 1)
		{
			return true;
		}
		// 只有"当前操控者本人的那一票"才需要复制；复制出来的票不再递归。
		Player voting = player;
		if (voting == null || voting.NetId != LocalContext.NetId.GetValueOrDefault())
		{
			return true;
		}
		_replicatingLeaderVote = true;
		try
		{
			foreach (Player other in players.Where((Player p) => p.NetId != voting.NetId))
			{
				__instance.PlayerVotedForMapCoord(other, source, destination);
			}
		}
		finally
		{
			_replicatingLeaderVote = false;
		}
		return true;
	}
}
