using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace OnePersonManyCharacters;

[HarmonyPatch(typeof(RunManager), "Abandon")]
internal static class LocalPartyAbandonPatch
{
	private static int _abandonInProgress;

	private static readonly MethodInfo IsAbandonedSetter = AccessTools.PropertySetter(typeof(RunManager), "IsAbandoned");

	internal static void ResetTransientState()
	{
		Volatile.Write(ref _abandonInProgress, 0);
	}

	[HarmonyPrefix]
	private static bool Prefix(RunManager __instance)
	{
		int num;
		if (PartyController.Active)
		{
			RunState runState = PartyController.RunState;
			if (runState != null)
			{
				IReadOnlyList<Player> players = runState.Players;
				if (players != null)
				{
					num = ((players.Count > 1) ? 1 : 0);
					goto IL_0027;
				}
			}
			num = 0;
			goto IL_0027;
		}
		goto IL_0031;
		IL_0031:
		return true;
		IL_0027:
		if (num != 0)
		{
			if (Interlocked.CompareExchange(ref _abandonInProgress, 1, 0) != 0)
			{
				return false;
			}
			TaskHelper.RunSafely(AbandonLocalParty(__instance));
			return false;
		}
		goto IL_0031;
	}

	private static async Task AbandonLocalParty(RunManager runManager)
	{
		try
		{
			RunState state = PartyController.RunState;
			if (state != null)
			{
				PartyController.SwitchTo(state.Players[0], refreshCombatUi: false, showMessage: false);
			}
			IsAbandonedSetter.Invoke(runManager, new object[1] { true });
			MegaCrit.Sts2.Core.Entities.Save.PostRunProgressUpdateResult result = default(MegaCrit.Sts2.Core.Entities.Save.PostRunProgressUpdateResult);
			bool hasResult = false;
			try
			{
				result = runManager.OnEnded(false);
				hasResult = true;
			}
			catch (Exception ex2)
			{
				ModLog.Error($"Failed to record abandoned local party run: {ex2}", 1);
				try
				{
					SaveManager.Instance.DeleteCurrentRun();
				}
				catch (Exception ex3)
				{
					Exception deleteException = ex3;
					ModLog.Error($"Failed to delete abandoned local party save: {deleteException}", 1);
				}
			}
			// 放弃也要走一遍"阵亡"演出：原版主动放弃是直接回主菜单，界面上什么都没有。
			// NRun.ShowGameOverScreen 就是战败时那条路（关地图/顶盖 → 推 NGameOverScreen），
			// 拿到 OnEnded 的结果就照它播一次；拿不到结果才退回原来的直接回主菜单。
			NGame game = NGame.Instance ?? throw new InvalidOperationException("Cannot leave the run because NGame is unavailable.");
			NRun run = NRun.Instance;
			if (hasResult && run != null && GodotObject.IsInstanceValid((GodotObject)(object)run))
			{
				run.ShowGameOverScreen(result);
			}
			else
			{
				await game.ReturnToMainMenuAfterRun();
			}
		}
		catch (Exception ex3)
		{
			Exception ex = ex3;
			ModLog.Error($"Failed to abandon local party run: {ex}", 1);
		}
		finally
		{
			Volatile.Write(ref _abandonInProgress, 0);
		}
	}
}
