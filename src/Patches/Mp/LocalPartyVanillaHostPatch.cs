using System;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.Blitz;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using MegaCrit.Sts2.Core.Nodes.Screens.DailyRun;
using MegaCrit.Sts2.Core.Nodes.Screens.Dread;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 单人小队 = 原版多人流程，一个像素都不自己画。
//
// 原版路径（NMultiplayerHostSubmenu.StartHostAsync）：
//   new NetHostGameService(...) → StartSteamHost(4) / StartENetHost(33771, 4)
//     → stack.GetSubmenuType<NCharacterSelectScreen>().InitializeMultiplayerAsHost(netService, 4) → Push
//
// 我们只改两件事：
//   1. 房主服务用 ENet 本地房（不走 Steam，好友看不到），人数上限按模组配置（最多 6）
//   2. 其余完全照抄原版：同样的五个模式、同样的 InitializeMultiplayerAsHost、同样的界面
[HarmonyPatch(typeof(NMultiplayerHostSubmenu), "StartHostAsync")]
internal static class LocalPartyVanillaHostPatch
{
	internal const int MaxPlayers = 6;

	// 由系统分配空闲端口，避免和用户自己开的原版房间冲突。
	internal const int LocalPort = 0;

	[HarmonyPrefix]
	private static bool Prefix(GameMode gameMode, bool isCustom, Control loadingOverlay, NSubmenuStack stack, ref Task __result)
	{
		// ★ 2026-12-20：只在「单人操控多名角色」按钮**自己推出来**的那张界面（SoloHostSubmenu）上才劫持。
		//   以前无条件拦截：玩家点原版「多人游戏」→ 建房也被换成 ENet 本地房、局内再被报成 Singleplayer，
		//   结果真联机 / 需要独立多人席位的 AI 队友模组一律用不了（"把多人房间强制转换成了单人模式"）。
		//   现在栈顶不是我们那张实例 ⇒ return true，原版 StartHostAsync 照常跑（Steam 房或原版 ENet 房）。
		NSubmenu? current = null;
		try
		{
			current = stack?.Peek();
		}
		catch
		{
		}
		if (current == null || !ReferenceEquals(current, LocalPartyRoom.SoloHostSubmenu))
		{
			return true;
		}
		__result = StartLocalHostAsync(gameMode, isCustom, loadingOverlay, stack);
		return false;
	}

	private static async Task StartLocalHostAsync(GameMode gameMode, bool isCustom, Control loadingOverlay, NSubmenuStack stack)
	{
		loadingOverlay.Visible = true;
		NetHostGameService? netService = null;
		try
		{
			netService = new NetHostGameService(PeerVersionInfo.LocalDefault());
			LocalPartyRoom.BeginHostSession(netService);
			if (netService.StartENetHost(LocalPort, MaxPlayers) is { } error)
				throw new InvalidOperationException($"本地小队建房失败：{error.GetReason()}");
			ModLog.Info($"Local party loopback host started (max {MaxPlayers}).", 1);

			// ---- 以下分派与原版 StartHostAsync 逐行对应，只把 4 换成 MaxPlayers ----
			if (isCustom)
			{
				NCustomRunScreen customScreen = stack.GetSubmenuType<NCustomRunScreen>();
				customScreen.InitializeMultiplayerAsHost(netService, MaxPlayers);
				stack.Push(customScreen); LocalPartyRoom.BindOwnedScreen(customScreen);
				return;
			}
			switch (gameMode)
			{
			case GameMode.Standard:
			{
				NCharacterSelectScreen screen = stack.GetSubmenuType<NCharacterSelectScreen>();
				screen.InitializeMultiplayerAsHost(netService, MaxPlayers);
				stack.Push(screen); LocalPartyRoom.BindOwnedScreen(screen);
				break;
			}
			case GameMode.Daily:
			{
				NDailyRunScreen screen = stack.GetSubmenuType<NDailyRunScreen>();
				screen.InitializeMultiplayerAsHost(netService);
				stack.Push(screen); LocalPartyRoom.BindOwnedScreen(screen);
				break;
			}
			case GameMode.Blitz:
			{
				NBlitzScreen screen = stack.GetSubmenuType<NBlitzScreen>();
				screen.InitializeMultiplayerAsHost(netService, MaxPlayers);
				stack.Push(screen); LocalPartyRoom.BindOwnedScreen(screen);
				break;
			}
			case GameMode.Dread:
			{
				NDreadScreen screen = stack.GetSubmenuType<NDreadScreen>();
				screen.InitializeMultiplayerAsHost(netService, MaxPlayers);
				stack.Push(screen); LocalPartyRoom.BindOwnedScreen(screen);
				break;
			}
			default:
				throw new InvalidOperationException($"Unsupported game mode for the local party lobby: {gameMode}");
			}
			await Task.CompletedTask;
		}
		catch (Exception ex)
		{
			LocalPartyRoom.EndSession();
			if (netService?.IsConnected == true) netService.Disconnect(NetError.Quit, now: true);
			ModLog.Error($"Failed to open the vanilla local party lobby: {ex}", 1);
			throw;
		}
		finally
		{
			// 与原版一致：无论成功、返回还是抛异常，遮罩都必须收掉，否则界面看得见却点不动。
			loadingOverlay.Visible = false;
		}
	}
}
