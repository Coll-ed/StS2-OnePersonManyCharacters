using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;

namespace OnePersonManyCharacters;

// 结束回合：必须**每个队员都结束**才轮到敌人（和联机一致）。
//
// 原版把这件事分成两个重载（0.114 反编译 CombatManager）：
//   public  bool AllPlayersReadyToEndTurn()              → 只是转发到私有重载
//   private bool AllPlayersReadyToEndTurn(CombatTurnState turnState)
//   {
//       flag = turnState.PlayersReadyToEndTurn.Count == turnState.State.Players.Count;
//       if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer) { … }
//       return true;          // ← 假联机（就是我们）永远 true！
//   }
// 也就是说：单机扩人下**谁按下"结束回合"都会立刻进敌人回合**，其余队员还没打。
// 旧的补丁挂的是 public 那个重载，而 CombatManager 内部调用点（832/979/1534 行）
// 走的全是私有重载 —— 所以那个补丁等于没生效。
//
// 现在直接挂私有重载，按"联机分支"的语义算：全员结束（死掉的算结束）且当前是玩家侧。
// 私有重载的参数类型 CombatTurnState 是 internal，所以从 CombatManager 的私有字段
// _turnState 拿当前状态，并用公开的 CombatState 做判定。
internal static class RequireEveryLocalPartyMemberToEndTurnPatch
{
	internal static readonly FieldInfo TurnStateField = AccessTools.Field(typeof(CombatManager), "_turnState")
		?? throw new MissingFieldException(typeof(CombatManager).FullName, "_turnState");

	internal static readonly MethodInfo PrivateOverload = typeof(CombatManager)
		.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic)
		.FirstOrDefault((MethodInfo method) => method.Name == "AllPlayersReadyToEndTurn" && method.GetParameters().Length == 1)
		?? throw new MissingMethodException(typeof(CombatManager).FullName, "AllPlayersReadyToEndTurn(CombatTurnState)");

	internal static bool Prefix(CombatManager __instance, ref bool __result)
	{
		if (!PartyController.Active)
		{
			return true;
		}
		CombatState? state = StateOf(__instance);
		if (state == null)
		{
			return true;
		}
		__result = state.CurrentSide == CombatSide.Player && state.Players.All((Player player) => player.Creature.IsDead || __instance.IsPlayerReadyToEndTurn(player));
		return false;
	}

	private static CombatState? StateOf(CombatManager combat)
	{
		object? turnState = TurnStateField.GetValue(combat);
		if (turnState == null)
		{
			return null;
		}
		return turnState.GetType().GetProperty("State", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(turnState) as CombatState;
	}
}

[HarmonyPatch]
internal static class LocalPartyEndTurnGatePatch
{
	private static MethodBase TargetMethod()
	{
		return RequireEveryLocalPartyMemberToEndTurnPatch.PrivateOverload;
	}

	private static bool Prefix(CombatManager __instance, ref bool __result)
	{
		return RequireEveryLocalPartyMemberToEndTurnPatch.Prefix(__instance, ref __result);
	}
}
