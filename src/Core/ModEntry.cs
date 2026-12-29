using System.IO;
using System.Linq;
using System.Reflection;
using BaseLib.Config;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

[ModInitializer("Initialize")]
public static class ModEntry
{
	internal const string ModId = "OnePersonManyCharacters";

	private static bool _gameplayPatchesInstalled;

	internal static Logger Logger { get; } = new Logger("OnePersonManyCharacters", (LogType)0);


	internal static PartyConfig Config { get; private set; } = new PartyConfig();


	/// <summary>
	///     JSON 设置（<c>settings.json</c>）：目前只有"要不要打诊断日志"。
	///     默认 <c>log=false</c> —— 正常游玩时本模组不往游戏日志里写东西（用户口径：防污染）。
	/// </summary>
	internal static PartySettings Settings { get; private set; } = new PartySettings();


	public static void Initialize()
	{
		var modDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
		Config = PartyConfig.Load(modDirectory);
		// 旧 config.ini 只做首次迁移种子：BaseLib 若已有可视化配置会覆盖这些值；
		// 若还没有配置文件，注册时会把种子后的数值写成新的 mod_configs/OnePersonManyCharacters.cfg。
		PartyModConfig.PartySize = Config.PartySize;
		PartyModConfig.CharacterIds = string.Join(", ", Config.CharacterIds);
		PartyModConfig.AutoSwitchAfterEndTurn = Config.AutoSwitchAfterEndTurn;
		PartyModConfig.HideTeammateHands = Config.HideTeammateHands;
		ModConfigRegistry.Register(ModId, new PartyModConfig());
		Settings = PartySettings.Load(modDirectory);
		ModLog.Enabled = Settings.Log;
		MainMenuIntegration.Initialize();
		CombatManager.Instance.TurnStarted += PartyController.OnTurnStarted;
		CombatManager.Instance.PlayerEndedTurn += PartyController.OnPlayerEndedTurn;
		CombatManager.Instance.CombatEnded += PartyController.OnCombatEnded;
		ModLog.Info($"Loaded OnePersonManyCharacters v{typeof(ModEntry).Assembly.GetName().Version} bootstrap. Party size={PartyModConfig.EffectivePartySize}, auto-switch={PartyModConfig.AutoSwitchAfterEndTurn}, hide-teammate-hands={PartyModConfig.HideTeammateHands}", 1);
	}

	internal static void InstallGameplayPatches()
	{
		if (!_gameplayPatchesInstalled)
		{
			Harmony val = new Harmony("OnePersonManyCharacters");
			try
			{
				ModLog.Info("Beginning deferred OnePersonManyCharacters gameplay patch installation.", 1);
				val.PatchAll();
				_gameplayPatchesInstalled = true;
			}
			catch
			{
				val.UnpatchAll("OnePersonManyCharacters");
				throw;
			}
			ModLog.Info("Completed deferred OnePersonManyCharacters gameplay patch installation after the main menu became ready.", 1);
			LogPatchSelfCheck(val);
		}
	}

	/// <summary>
	/// 补丁自检。为什么要有它：Harmony 的 <c>PatchAll()</c> 只挂带 <c>[HarmonyPatch]</c> 的类，
	/// 缺了特性就**静默跳过** —— 代码写得再对，运行时也一次都不执行。
	/// v0.23.0 的 "事件逐人决策" 就是这么整段失效的（日志里没有任何报错可查）。
	/// 所以启动时把"到底挂上了没有"写成日志，下次同一类错误一眼就能看见。
	/// </summary>
	private static void LogPatchSelfCheck(Harmony harmony)
	{
		try
		{
			int patched = harmony.GetPatchedMethods().Count();
			ModLog.Info($"Patch self-check: OnePersonManyCharacters patched {patched} game method(s).", 1);
			ReportPatched(harmony, typeof(EventSynchronizer), "ChooseLocalOption", "per-member event choices (LeaderEventChoicePatch)");
			ReportPatched(harmony, typeof(RunManager), "Proceed", "room-exit gate (PartyRoomExitGatePatch)");
			ReportPatched(harmony, typeof(RestSiteSynchronizer), "ChooseLocalOption", "per-member rest-site choices (SequentialRestSiteChoicePatch)");
			ReportPatched(harmony, typeof(NGame), "StartNewMultiplayerRun", "local party launch diversion");
		}
		catch (System.Exception ex)
		{
			ModLog.Warn("Patch self-check could not run: " + ex.Message, 1);
		}
	}

	private static void ReportPatched(Harmony harmony, System.Type owner, string methodName, string what)
	{
		MethodBase? target = AccessTools.Method(owner, methodName);
		if (target == null)
		{
			ModLog.Error($"Patch self-check: {owner.Name}.{methodName} not found — {what} is NOT installed.", 1);
			return;
		}
		Patches? info = Harmony.GetPatchInfo(target);
		bool ours = info != null && info.Owners.Contains("OnePersonManyCharacters");
		if (ours)
		{
			ModLog.Info($"Patch self-check: {owner.Name}.{methodName} patched by OnePersonManyCharacters = True ({what}).", 1);
			return;
		}
		ModLog.Error($"Patch self-check: {owner.Name}.{methodName} patched by OnePersonManyCharacters = False — {what} will fall back to vanilla.", 1);
	}
}
