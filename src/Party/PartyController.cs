using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

internal static class PartyController
{
	private static readonly MethodInfo PlayerActionsDisabledSetter = AccessTools.PropertySetter(typeof(CombatManager), "PlayerActionsDisabled");

	// 原版 NFullscreenTextVfx.Create 里写死的路径；切人横幅是它的唯一用处。
	private const string BannerScenePath = "res://scenes/vfx/vfx_fullscreen_text.tscn";

	private static IReadOnlyList<Player> _armedPlayers = Array.Empty<Player>();

	private static IReadOnlyList<Type> _pendingCharacterTypes = Array.Empty<Type>();
	private static IReadOnlyList<Player> _pendingDailyPlayers = Array.Empty<Player>();

	private static IReadOnlyList<string> _pendingPlayerNames = Array.Empty<string>();

	private static bool _pendingPartyLaunch;

	private static readonly Dictionary<ulong, string> PlayerNames = new Dictionary<ulong, string>();

	private static bool _switching;

	public static bool Active { get; private set; }

	public static RunState? RunState { get; private set; }

	public static int ActiveSlot { get; private set; }

	public static IReadOnlyList<Player> CreateParty(Player leader)
	{
		if (_pendingDailyPlayers.Count > 0)
		{
			var daily = _pendingDailyPlayers;
			_pendingDailyPlayers = Array.Empty<Player>();
			_pendingCharacterTypes = Array.Empty<Type>();
			if (!ReferenceEquals(daily[0], leader))
				throw new InvalidOperationException("Daily local party leader did not match the lobby.");
			ModLog.Info("Created assigned daily party: " + string.Join(", ", daily.Select(p => p.Character.Id.Entry)), 1);
			return daily;
		}
		Player leader2 = leader;
		List<Player> list = new List<Player> { leader2 };
		ulong nextId = 2;
		ulong NextId()
		{
			if (nextId == leader2.NetId) nextId++;
			return nextId++;
		}
		List<CharacterModel> list2 = ModelDb.AllCharacters.Where((CharacterModel c) => leader2.UnlockState.Characters.Any((CharacterModel u) => ((object)u).GetType() == ((object)c).GetType())).ToList();
		if (_pendingCharacterTypes.Count > 0)
		{
			try
			{
				foreach (Type configuredType in _pendingCharacterTypes.Take(LocalPartyVanillaHostPatch.MaxPlayers).Skip(1))
				{
					CharacterModel val = ((IEnumerable<CharacterModel>)list2).FirstOrDefault((Func<CharacterModel, bool>)((CharacterModel c) => ((object)c).GetType() == configuredType));
					if (val != null)
					{
						list.Add(Player.CreateForNewRun(val, leader2.UnlockState, NextId()));
					}
				}
			}
			finally
			{
				_pendingCharacterTypes = Array.Empty<Type>();
			}
			// 组建界面上明确选了几个人就是几个人：只有 1 个 = 普通单人局，
			// 不再像上游那样按 config.ini 的 size 偷偷补齐（否则"我只要 1 人"会变成 3 人）。
			ModLog.Info("Created selected local party: " + string.Join(", ", list.Select((Player p) => ((AbstractModel)p.Character).Id.Entry)), 1);
			return list;
		}
		foreach (string configuredId in PartyModConfig.EffectiveCharacterIds)
		{
			CharacterModel val2 = ((IEnumerable<CharacterModel>)list2).FirstOrDefault((Func<CharacterModel, bool>)((CharacterModel c) => ((AbstractModel)c).Id.Entry.Equals(configuredId, StringComparison.OrdinalIgnoreCase) || ((object)c).GetType().Name.Equals(configuredId, StringComparison.OrdinalIgnoreCase)));
			if (val2 != null)
			{
				list.Add(Player.CreateForNewRun(val2, leader2.UnlockState, NextId()));
				if (list.Count >= PartyModConfig.EffectivePartySize)
				{
					break;
				}
			}
		}
		foreach (CharacterModel item in list2.Where((CharacterModel character) => ((object)character).GetType() != ((object)leader2.Character).GetType()))
		{
			if (list.Count >= PartyModConfig.EffectivePartySize)
			{
				break;
			}
			list.Add(Player.CreateForNewRun(item, leader2.UnlockState, NextId()));
		}
		int num = 0;
		while (list.Count < PartyModConfig.EffectivePartySize && list2.Count > 0)
		{
			CharacterModel val3 = list2[num % list2.Count];
			list.Add(Player.CreateForNewRun(val3, leader2.UnlockState, NextId()));
			num++;
		}
		if (list.Count < 2)
		{
			ModLog.Warn("One person running multiple needs at least one unlocked character. Starting a normal single-player run.", 1);
			return (IReadOnlyList<Player>)(object)new Player[1] { leader2 };
		}
		ModLog.Info("Created local party: " + string.Join(", ", list.Select((Player p) => ((AbstractModel)p.Character).Id.Entry)), 1);
		return list;
	}

	public static void ConfigureNextParty(IReadOnlyList<CharacterModel> characters, IReadOnlyList<string> playerNames)
	{
		_pendingDailyPlayers = Array.Empty<Player>();
		_pendingCharacterTypes = characters.Select((CharacterModel character) => ((object)character).GetType()).ToArray();
		_pendingPlayerNames = NormalizeNames(playerNames, characters.Count);
		_pendingPartyLaunch = true;
		SaveNames(_pendingPlayerNames);
	}

	// A daily challenge can legitimately assign characters the host has not unlocked.
	// Preserve the actual native lobby-generated players instead of filtering them on launch.
	public static void ConfigureNextDailyParty(IReadOnlyList<Player> players, IReadOnlyList<string> playerNames)
	{
		ConfigureNextParty(players.Select(p => p.Character).ToArray(), playerNames);
		_pendingDailyPlayers = players.ToArray();
	}

	public static void ClearPendingParty()
	{
		_pendingDailyPlayers = Array.Empty<Player>();
		_pendingCharacterTypes = Array.Empty<Type>();
		_pendingPlayerNames = Array.Empty<string>();
		_pendingPartyLaunch = false;
	}

	public static bool ConsumePendingPartyLaunch()
	{
		if (!_pendingPartyLaunch)
		{
			return false;
		}
		_pendingPartyLaunch = false;
		return true;
	}

	public static bool IsSavedLocalPartyRun(RunState state)
	{
		return state.Players.Count > 1 && RunManager.Instance.IsSingleplayerOrFakeMultiplayer;
	}

	public static void ArmForRun(IReadOnlyList<Player> players)
	{
		_armedPlayers = players;
		Active = players.Count > 1;
		ActiveSlot = 0;
		PartyRuntimePoller.EnsureInstalled();
		LocalPartyTreasureCoordinator.InstallPatches();
		LocalContext.NetId = players[0].NetId;
		ApplyNames(players, (_pendingPlayerNames.Count > 0) ? _pendingPlayerNames : LoadSavedNames(players.Count));
		_pendingPlayerNames = Array.Empty<string>();
		// 钥匙（红/绿/蓝）是队伍共享的：谁捡到就复制给其他队员，
		// 否则"全队有三把钥匙"这件事只对某一个人成立（Act4 心脏模组就是按全队判定）。
		PartyKeyShare.Hook(players);
		// 注意：自动接手（PartyAutoAdvance）**不能在这里挂**。
		// 这里在 RunState.CreateForNewRun 内部，RunManager 的同步器（Event/RestSite/Treasure）还没创建，
		// 挂上去就是三个 null（v0.23.0 的 `rest=False, events=False, treasure=False`）。
		// 真正的挂载点在 SetRun —— 它跑在 RunManager.Launch 之后。
		WarmBannerScene();
	}

	public static void SetRun(RunState state, bool active)
	{
		RunState = state;
		Active = active;
		_armedPlayers = state.Players;
		ActiveSlot = Math.Max(0, state.Players.ToList().FindIndex((Player p) => p.NetId == LocalContext.NetId));
		if (Active)
		{
			PartyRuntimePoller.EnsureInstalled();
			LocalPartyTreasureCoordinator.InstallPatches();
			ApplyNames(state.Players, LoadSavedNames(state.Players.Count));
			// 自动接手的挂载点：SetRun 跑在 RunManager.Launch() 之后，
			// 这时 Event/RestSite/Treasure 三个同步器都建好了，订阅才不会挂空。
			PartyAutoAdvance.Hook();
			SwitchToSlot(ActiveSlot, showMessage: false);
		}
		else
		{
			PartyAutoAdvance.Unhook();
			PlayerNames.Clear();
		}
	}

	public static IReadOnlyList<string> LoadSavedNames(int count)
	{
		try
		{
			string path = NamesFilePath();
			if (File.Exists(path))
			{
				string[] array = JsonSerializer.Deserialize<string[]>(File.ReadAllText(path));
				if (array != null && array.Length > 0)
				{
					return NormalizeNames(array, count);
				}
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn("Failed to load local party names: " + ex.Message, 1);
		}
		return NormalizeNames(Array.Empty<string>(), count);
	}

	public static bool TryGetCustomPlayerName(ulong playerId, out string name)
	{
		if (Active && PlayerNames.TryGetValue(playerId, out string value))
		{
			name = value;
			return true;
		}
		name = "";
		return false;
	}

	public static string GetDisplayName(Player player)
	{
		string name;
		return TryGetCustomPlayerName(player.NetId, out name) ? name : ((AbstractModel)player.Character).Id.Entry;
	}

	public static void SwitchToSlot(int slot, bool showMessage)
	{
		IReadOnlyList<Player> readOnlyList = CurrentPlayers();
		if (Active && slot >= 0 && slot < readOnlyList.Count && (!CombatManager.Instance.IsInProgress || !readOnlyList[slot].Creature.IsDead))
		{
			TrySwitchByUser(readOnlyList[slot], showMessage);
		}
	}

	/// <summary>
	/// 玩家主动切人（F1–F6 / Tab / 点头像 / 切人按钮）——**随时可以切，不设闸门**（用户要求）。
	/// 已经结束回合的队员也切得过去：切过去时先撤销他的"结束回合"（原版 <c>TryUndoReadyToEndTurn</c>），
	/// 这样"P1 结束回合后想起还有药没用，切回 P1"就能继续操作。
	/// 自动流程（奖励轮换、商店轮换、换幕确认、死亡兜底）走 <see cref="SwitchTo"/>，不会替别人撤销结束回合。
	/// </summary>
	public static bool TrySwitchByUser(Player player, bool showMessage)
	{
		SwitchTo(player, true, showMessage, unEndTurn: true);
		return LocalContext.NetId == player.NetId;
	}

	// 当前操控的角色（拿不到就退回第 0 号）。"队长"的语义全靠它 —— 不是固定 P1。
	public static Player CurrentPlayer
	{
		get
		{
			IReadOnlyList<Player> players = CurrentPlayers();
			Player? me = ((RunState != null && LocalContext.NetId.HasValue) ? RunState.GetPlayer(LocalContext.NetId.Value) : null);
			return me ?? players[0];
		}
	}



	/// <summary>
	/// 轮到下一个队员。<paramref name="unEndTurn"/> = 玩家主动切（Tab / 切人按钮）：
	/// 谁都切得过去，必要时撤销他的结束回合；自动换人（结束回合后自动交给下一位）传 false，
	/// 只挑"还没结束回合"的人，不给别人白送一个回合。
	/// </summary>
	public static void SwitchToNextAvailable(bool showMessage, bool unEndTurn = true)
	{
		IReadOnlyList<Player> readOnlyList = CurrentPlayers();
		if (!Active || readOnlyList.Count == 0)
		{
			return;
		}
		CombatManager instance = CombatManager.Instance;
		for (int i = 1; i <= readOnlyList.Count; i++)
		{
			int index = (ActiveSlot + i) % readOnlyList.Count;
			Player val = readOnlyList[index];
			if (val.Creature.IsDead)
			{
				continue;
			}
			if (unEndTurn || !instance.IsInProgress || !instance.IsPlayerReadyToEndTurn(val))
			{
				SwitchTo(val, refreshCombatUi: true, showMessage, unEndTurn);
				break;
			}
		}
	}

	/// <param name="caller">谁触发的（编译器自动填调用方方法名）：用来在日志里定位"谁在反复切人"。</param>
	public static void SwitchTo(Player player, bool refreshCombatUi, bool showMessage, bool unEndTurn = false, [CallerMemberName] string caller = "")
	{
		Player player2 = player;
		if (!Active || _switching || (CombatManager.Instance.IsInProgress && player2.Creature.IsDead))
		{
			return;
		}
		// 用户明确要求：切人不受限制 —— 正在拖动/选牌时也允许切。
		// 那个人的动作只是"暂停"，状态留在游戏里（不是取消、不是死亡），切回来还能继续。
		if (refreshCombatUi && CombatManager.Instance.IsInProgress)
		{
			NCombatRoom instance = NCombatRoom.Instance;
			NCombatUi val = ((instance != null) ? instance.Ui : null);
			if (val != null && (val.Hand.InCardPlay || val.Hand.IsInCardSelection))
			{
				ModLog.Info("Switching while a card play/selection is active (the previous member's state is left as-is).", 1);
			}
		}
		IReadOnlyList<Player> source = CurrentPlayers();
		int num = source.ToList().FindIndex((Player p) => p == player2);
		if (num < 0)
		{
			return;
		}
		if (!PartyRewardsFlow.CanSwitchTo(player2)) return;
		_switching = true;
		try
		{
			ActiveSlot = num;
			LocalContext.NetId = player2.NetId;
			// 调用者标记：用户 05:30 日志里升幕时连跳了四次 P1↔P2，但看不出是谁在切。
			// 现在每条都能追到来源（PartyActChangeFlow / PartyRewardsFlow / AllowRoomExit …）。
			ModLog.Info($"Switching to member {player2.NetId} (from {caller}, slot {num + 1}).", 1);
			RewriteSynchronizerLocalPlayerIds(player2.NetId);
			if (unEndTurn) SequentialRestSiteChoicePatch.Rebind(player2);
			// 奖励是"每人一份"的界面：切过去以后必须换成新操控者的那一份，
			// 否则还停在别人的奖励界面上，等于替别人选奖励。
			PartyRewardsFlow.OnLocalPlayerChanged(player2);
			// 界面按人独立：上一个人开着的界面不能跟着过来（地图就是典型），
			// 否则他关掉的是别人的界面、他的票也投不出去（原版要全队投票才移动）。
			PartyScreenFlow.OnLocalPlayerChanged(player2);
			RunState runState = RunState;
			if (runState != null)
			{
				PassiveUiRebinder.Rebind(runState, player2);
			}
			MerchantUiRebinder.Rebind(player2);
			if (refreshCombatUi && CombatManager.Instance.IsInProgress)
			{
				CombatState val2 = CombatManager.Instance.DebugOnlyGetState();
				if (val2 != null)
				{
					NCombatRoom instance2 = NCombatRoom.Instance;
					NCombatUi val3 = ((instance2 != null) ? instance2.Ui : null);
					if (val3 != null)
					{
						// 玩家主动切过来的：他要是已经结束过回合，就先撤销（原版 TryUndoReadyToEndTurn），
						// 否则 SynchronizeLocalActionState 会把他的操作禁用，看起来就是"切回来也动不了"。
						if (unEndTurn)
						{
							TryUndoEndTurn(player2);
						}
						SynchronizeLocalActionState(CombatManager.Instance, val2, player2);
						CombatUiRebinder.Rebind(val3, val2, player2);
					}
				}
			}
			PartyStolenCardViews.Sync(player2.NetId);
			HighlightActiveCreature(player2);
			PartyAvatarRow.SetCurrent(player2);
			if (showMessage)
			{
				ShowSwitchMessage(player2, num);
			}
		}
		catch (Exception value)
		{
			ModLog.Error($"Failed to switch local party member: {value}", 1);
		}
		finally
		{
			_switching = false;
		}
	}

	public static void OnTurnStarted(CombatState state)
	{
		if (!Active)
		{
			return;
		}
		// 回合开始不再强行拉回队长：当前操控的队员还活着就保持视线不动，
		// 只有他死了（或找不到当前操控者）才顺势切到第一个活着的队员。
		RunState runState = RunState;
		Player val = null;
		if (runState != null && LocalContext.NetId.HasValue)
		{
			val = runState.GetPlayer(LocalContext.NetId.Value);
		}
		if (val == null || val.Creature.IsDead)
		{
			val = ((IEnumerable<Player>)state.Players).FirstOrDefault((Func<Player, bool>)((Player p) => !p.Creature.IsDead));
		}
		if (val != null)
		{
			SwitchTo(val, refreshCombatUi: true, showMessage: false);
		}
	}

	public static void OnPlayerEndedTurn(Player player, bool _)
	{
		if (Active && PartyModConfig.AutoSwitchAfterEndTurn && player.NetId == LocalContext.NetId)
		{
			ModLog.Info($"Auto-switch: member {player.NetId} ended their turn; handing control to the next member who can still act.", 1);
			Callable val = Callable.From((Action)delegate
			{
				// 自动换人只挑"还没结束回合"的人，不给别人白送一个回合（unEndTurn: false）
				SwitchToNextAvailable(showMessage: true, unEndTurn: false);
			});
			val.CallDeferred();
		}
	}

	public static void OnPlayerDied(Player player)
	{
		if (Active && player.NetId == LocalContext.NetId)
		{
			QueueSwitchAwayFromDeadPlayer(player, 60);
		}
	}

	private static void QueueSwitchAwayFromDeadPlayer(Player deadPlayer, int attemptsRemaining)
	{
		Player deadPlayer2 = deadPlayer;
		Callable val = Callable.From((Action)delegate
		{
			if (Active && deadPlayer2.NetId == LocalContext.NetId)
			{
				IReadOnlyList<Player> source = CurrentPlayers();
				CombatManager combat = CombatManager.Instance;
				Player val2 = ((IEnumerable<Player>)source).FirstOrDefault((Func<Player, bool>)((Player candidate) => !candidate.Creature.IsDead && (!combat.IsInProgress || !combat.IsPlayerReadyToEndTurn(candidate))));
				if (val2 == null)
				{
					val2 = ((IEnumerable<Player>)source).FirstOrDefault((Func<Player, bool>)((Player candidate) => !candidate.Creature.IsDead));
				}
				if (val2 != null)
				{
					SwitchTo(val2, combat.IsInProgress, showMessage: true);
					if (deadPlayer2.NetId == LocalContext.NetId && attemptsRemaining > 0)
					{
						QueueSwitchAwayFromDeadPlayer(deadPlayer2, attemptsRemaining - 1);
					}
				}
			}
		});
		val.CallDeferred();
	}

	public static void OnCombatEnded(CombatRoom _)
	{
		// 战斗结束后战斗 UI 会被原版重建，缓存必须失效，否则下一场会误判"内容没变"而不刷新。
		CombatUiRebinder.ResetBinding();
	}

	public static void ResetAfterRun()
	{
		ResetTransientFlowState();
		Active = false;
		RunState = null;
		ActiveSlot = 0;
		_armedPlayers = Array.Empty<Player>();
		PlayerNames.Clear();
		PartyKeyShare.Reset();
		ClearPendingParty();
	}

	public static void ResetTransientFlowState()
	{
		_switching = false;
		PassiveUiRebinder.ResetBinding();
		CombatUiRebinder.ResetBinding();
		LeaderEventChoicePatch.ResetTransientState();
		HookChoiceOwnerPatch.ResetTransientState();
		PartyRewardsFlow.Reset();
		PartyMerchantFlow.Reset();
		PartyScreenFlow.Reset();
		PartyHandProjection.Reset();
		PartyAutoAdvance.Unhook();
		LocalPartyTreasureCoordinator.Reset();
		LocalPartyAbandonPatch.ResetTransientState();
	}

	private static IReadOnlyList<Player> CurrentPlayers()
	{
		RunState? runState = RunState;
		return ((runState != null) ? runState.Players : null) ?? _armedPlayers;
	}

	private static void ApplyNames(IReadOnlyList<Player> players, IReadOnlyList<string> names)
	{
		PlayerNames.Clear();
		for (int i = 0; i < players.Count; i++)
		{
			string name = ((i < names.Count) ? names[i] : $"P{i + 1}");
			PlayerNames[players[i].NetId] = NormalizeName(name, i);
		}
	}

	private static IReadOnlyList<string> NormalizeNames(IReadOnlyList<string> names, int count)
	{
		string[] array = new string[count];
		for (int i = 0; i < count; i++)
		{
			array[i] = NormalizeName((i < names.Count) ? names[i] : "", i);
		}
		return array;
	}

	private static string NormalizeName(string? name, int slot)
	{
		string text = (name ?? "").Trim();
		if (text.Length == 0)
		{
			text = $"P{slot + 1}";
		}
		return (text.Length <= 20) ? text : text.Substring(0, 20);
	}

	private static void SaveNames(IReadOnlyList<string> names)
	{
		try
		{
			File.WriteAllText(NamesFilePath(), JsonSerializer.Serialize(names));
		}
		catch (Exception ex)
		{
			ModLog.Warn("Failed to save local party names: " + ex.Message, 1);
		}
	}

	private static string NamesFilePath()
	{
		return ProjectSettings.GlobalizePath("user://OnePersonManyCharacters-player-names.json");
	}

	// 只缓存同步器的元数据，不缓存属于旧存档的实例。不能遍历每个属性并执行任意 getter。
	private static readonly (PropertyInfo Property, FieldInfo Field)[] LocalIdFields = typeof(RunManager)
		.GetProperties(BindingFlags.Instance | BindingFlags.Public)
		.Where(p => p.Name.EndsWith("Synchronizer", StringComparison.Ordinal) && p.CanRead && p.GetIndexParameters().Length == 0)
		.Select(p => (Property: p, Field: AccessTools.Field(p.PropertyType, "_localPlayerId")))
		.Where(pair => pair.Field?.FieldType == typeof(ulong)).ToArray();

	private static void RewriteSynchronizerLocalPlayerIds(ulong playerId)
	{
		var instance = RunManager.Instance;
		foreach (var (property, field) in LocalIdFields)
		{
			try
			{
				if (property.GetValue(instance) is { } synchronizer) field.SetValue(synchronizer, playerId);
			}
			catch (Exception ex)
			{
				ModLog.Warn($"Could not rebind {property.Name} to {playerId}: {ex.Message}", 1);
			}
		}
	}

	/// <summary>
	/// 撤销这名队员的"结束回合"。原版 <c>CombatManager.TryUndoReadyToEndTurn(player)</c> 会把它从
	/// <c>PlayersReadyToEndTurn</c> 里移除、把 <c>PlayerActionsDisabled</c> 复位、并触发 <c>PlayerUnendedTurn</c>
	/// —— 正是结束回合按钮旁边那个"撤销"按钮走的同一条路。
	/// 有些情况原版不允许撤销（Void Form、Pael's Eye、已死亡，见 <c>CanUnEndTurn</c>），那就尊重原版。
	/// </summary>
	private static void TryUndoEndTurn(Player player)
	{
		CombatManager combat = CombatManager.Instance;
		if (!combat.IsInProgress || !combat.IsPlayerReadyToEndTurn(player))
		{
			return;
		}
		if (!combat.CanUnEndTurn(player))
		{
			ModLog.Info($"Member {player.NetId} already ended their turn and the game won't let it be undone.", 1);
			return;
		}
		combat.TryUndoReadyToEndTurn(player);
		ModLog.Info($"Undid the end-turn of member {player.NetId} so they can act again.", 1);
	}

	private static void SynchronizeLocalActionState(CombatManager combat, CombatState state, Player player)
	{
		bool flag = (int)state.CurrentSide != 1 || player.Creature.IsDead || combat.IsPlayerReadyToEndTurn(player);
		PlayerActionsDisabledSetter.Invoke(combat, new object[1] { flag });
	}

	private static void HighlightActiveCreature(Player active)
	{
		if (NCombatRoom.Instance == null)
		{
			return;
		}
		foreach (Player item in CurrentPlayers())
		{
			NCreature creatureNode = NCombatRoom.Instance.GetCreatureNode(item.Creature);
			if (creatureNode != null)
			{
				((CanvasItem)creatureNode.Visuals).Modulate = (Color)((item == active) ? Colors.White : new Color(0.55f, 0.55f, 0.55f, 1f));
			}
		}
	}

	private static void ShowSwitchMessage(Player player, int slot)
	{
		if (NGame.Instance == null)
		{
			return;
		}
		WarmBannerScene();
		NFullscreenTextVfx? banner = NFullscreenTextVfx.Create($"P{slot + 1}: {GetDisplayName(player)}");
		if (banner != null)
		{
			((Node)NGame.Instance).AddChild((Node)(object)banner, false, (InternalMode)0);
		}
	}

	internal static void ShowPartyNotice(string text)
	{
		if (NGame.Instance == null)
		{
			return;
		}
		WarmBannerScene();
		NFullscreenTextVfx? banner = NFullscreenTextVfx.Create(text);
		if (banner != null)
		{
			((Node)NGame.Instance).AddChild((Node)(object)banner, false, (InternalMode)0);
		}
	}

	// 切人横幅用的是原版 vfx_fullscreen_text 场景，但 NFullscreenTextVfx.Create 走的是
	// PreloadManager.Cache.GetScene(path)：缓存里没有就**当场同步读盘**，并打
	//   Asset not cached: res://scenes/vfx/vfx_fullscreen_text.tscn
	// 用户 2026-11-30 02:05 那局日志里这条出现 5 次（每换一次资源缓存就可能被清一次）——
	// 切人时的顿感有一部分就是它。开局先塞进缓存，之后每次只是实例化。
	private static void WarmBannerScene()
	{
		try
		{
			if (PreloadManager.Cache.ContainsKey(BannerScenePath))
			{
				return;
			}
			PackedScene? scene = GD.Load<PackedScene>(BannerScenePath);
			if (scene != null)
			{
				PreloadManager.Cache.SetAsset(BannerScenePath, scene);
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn("Failed to preload the switch banner scene: " + ex.Message, 1);
		}
	}
}
