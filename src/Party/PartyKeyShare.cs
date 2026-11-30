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
/// 谁捡到钥匙，就复制给其他队员（按类型识别：类型名以 Key 结尾，正好是这三把）。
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
		if (!relicType.Name.EndsWith("Key", StringComparison.Ordinal))
		{
			return;
		}
		RunState? runState = PartyController.RunState;
		Player? owner = relic.Owner;
		if (runState == null || owner == null)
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
