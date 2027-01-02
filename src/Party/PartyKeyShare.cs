using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

/// <summary>
/// 钥匙（红/绿/蓝）在"一个人控多角色"里必须是**队伍共享**的。
///
/// 依据（反编译 Act4Heart 工坊模组 3747537811 的 <c>KeyDoor.EveryoneHasAllKeys</c>）：
/// <code>
/// foreach (Player player in RunManager.Instance.State.Players)
///     if (player.GetRelic&lt;EmeraldKey&gt;() == null || ... ) return false;
/// </code>
/// 它要求**队伍里每一个人**都拿齐三把钥匙 —— 只要有一个人没有，门口就是「需要全部 3 把钥匙」。
/// 我们的队伍是本地扩出来的多角色，钥匙是各自拾取的（P2 拿齐了、P1 没有），于是一直判定为未解锁。
///
/// 这不是去改那个模组，而是把语义补对：多人本来就是这个队伍共有一套钥匙。
/// 谁捡到钥匙，就复制给其他队员（只认可 Act4Heart 门检查的三种类型）。
/// </summary>
internal static class PartyKeyShare
{
	private static readonly List<Player> Hooked = new List<Player>();

	private static bool _mirroring;

	private static readonly MethodInfo ObtainGeneric = AccessTools.Method(typeof(RelicCmd), "Obtain", new Type[1] { typeof(Player) });

	internal static void Hook(IReadOnlyList<Player> players)
	{
		try
		{
			foreach (Player player in players)
			{
				player.RelicObtained -= OnRelicObtained;
				player.RelicObtained += OnRelicObtained;
				if (!Hooked.Contains(player))
				{
					Hooked.Add(player);
				}
			}
			// 读档静默恢复遗物，不会触发 RelicObtained。先快照再发放，避免枚举时改动。
			var run = PartyController.RunState;
			if (!PartyController.Active || run == null) return;
			var alive = players.Where(p => ReferenceEquals(p.RunState, run) && !p.Creature.IsDead).ToArray();
			var shared = alive.SelectMany(p => p.Relics).Select(r => r.GetType()).Where(IsShared).Distinct().ToArray();
			foreach (var type in shared)
				foreach (var member in alive)
					if (!HasKeyOfType(member, type)) Give(member, type);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not hook key sharing on the local party: {ex.Message}", 1);
		}
	}

	internal static void Reset()
	{
		foreach (Player player in Hooked)
		{
			try
			{
				player.RelicObtained -= OnRelicObtained;
			}
			catch
			{
			}
		}
		Hooked.Clear();
		_mirroring = false;
	}

	private static void OnRelicObtained(RelicModel relic)
	{
		if (_mirroring || !PartyController.Active || relic == null)
		{
			return;
		}
		Type relicType = relic.GetType();
		if (!IsShared(relicType))
		{
			return;
		}
		RunState? runState = PartyController.RunState;
		Player? owner = relic.Owner;
		if (runState == null || owner == null || !ReferenceEquals(owner.RunState, runState) ||
			!runState.Players.Any(p => ReferenceEquals(p, owner)))
		{
			return;
		}
		foreach (Player other in runState.Players)
		{
			if (other == owner || other.Creature.IsDead || HasKeyOfType(other, relicType))
			{
				continue;
			}
			Give(other, relicType);
		}
	}

	internal static bool IsShared(Type type) => type.Assembly.GetName().Name == "Act4Heart" &&
		type.FullName is "Act4Heart.Keys.EmeraldKey" or "Act4Heart.Keys.RubyKey" or "Act4Heart.Keys.SapphireKey";

	private static bool HasKeyOfType(Player player, Type relicType)
	{
		return player.Relics.Any((RelicModel r) => r != null && r.GetType() == relicType);
	}

	private static void Give(Player player, Type relicType)
	{
		if (ObtainGeneric == null)
		{
			ModLog.Warn("Could not find RelicCmd.Obtain<T>(Player); keys stay per-member.", 1);
			return;
		}
		_mirroring = true;
		try
		{
			object? task = ObtainGeneric.MakeGenericMethod(relicType).Invoke(null, new object[1] { player });
			if (task is Task likeTask)
			{
				TaskHelper.RunSafely(likeTask);
			}
			ModLog.Info($"Key relic {relicType.Name} shared with member {player.NetId} (party-wide keys).", 1);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not share key relic {relicType.Name} with member {player.NetId}: {ex.Message}", 1);
		}
		finally
		{
			_mirroring = false;
		}
	}
}

// 已生成的奖励仍由 RelicReward.OnSelect 正常结算，复用本人的已有钥匙。
[HarmonyPatch(typeof(RelicCmd), nameof(RelicCmd.Obtain), new[] { typeof(RelicModel), typeof(Player), typeof(int) })]
internal static class PartyDuplicateKeyPatch
{
	private static bool Prefix(RelicModel relic, Player player, ref Task<RelicModel> __result)
	{
		if (!PartyController.Active || relic == null || player == null ||
			!PartyKeyShare.IsShared(relic.GetType())) return true;
		var run = PartyController.RunState;
		if (run == null || !ReferenceEquals(player.RunState, run) ||
			!run.Players.Any(p => ReferenceEquals(p, player))) return true;
		var owned = player.Relics.FirstOrDefault(r => r.GetType() == relic.GetType());
		if (owned == null) return true;
		__result = Task.FromResult(owned);
		return false;
	}
}
