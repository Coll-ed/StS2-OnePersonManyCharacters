using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 原版多人房 → 本地小队房。
//
// 全照原版机制抄：
//   · 房主加人：StartRunLobby.TryAddPlayerInFirstAvailableSlot(...)（原版收到客户端 join 响应后就是调它）
//                + 触发 StartRunLobby.PlayerConnected 事件 → NRemoteLobbyPlayerContainer 自己长出一行
//   · 踢人：     Players.RemoveAt + InputSynchronizer.OnPlayerDisconnected + PlayerDisconnected 事件
//   · 开局：     把房里的角色名单交给单机扩人开局（假 peer 进不了网络动作队列，那条路会卡死）
internal static class LocalPartyRoom
{
	private static readonly MethodInfo? TryAddPlayer = AccessTools.Method(typeof(StartRunLobby), "TryAddPlayerInFirstAvailableSlot");

	private static readonly FieldInfo? PlayerConnectedEvent = AccessTools.Field(typeof(StartRunLobby), "PlayerConnected");

	private static readonly FieldInfo? PlayerDisconnectedEvent = AccessTools.Field(typeof(StartRunLobby), "PlayerDisconnected");

	internal static bool IsLocalRoom { get; set; }

	/// <summary>
	///     主菜单「单人操控多名角色」按钮自己推出来的那张原版多人房界面实例（见 MainMenuIntegration.OpenSoloPartySubmenu）。
	///     LocalPartyVanillaHostPatch 只在栈顶是**这一个实例**时才把开局房主换成 ENet 本地房；
	///     玩家自己从原版「多人游戏」进去时栈顶是原版自己的界面实例 ⇒ 原样走原版（Steam 房），
	///     不会被本模组劫持成单人房（2026-12-20：AI 队友类模组需要真多人房，之前被这里挡死）。
	/// </summary>
	internal static NMultiplayerHostSubmenu? SoloHostSubmenu { get; set; }

	internal static StartRunLobby? Lobby { get; private set; }

	internal static bool IsActive => IsLocalRoom && Lobby != null;

	/// <summary>
	///     本次「单人操控多名角色」自己创建的房对象，生命周期独立于大厅 UI。
	///     大厅清理会把 <see cref="IsLocalRoom"/>/<see cref="Lobby"/> 清掉；但点“启程”后的异步开局
	///     仍要凭它认出“这是我们的本地小队房”，否则会掉回原版多人 Host 开局并留下没有 RunLobby 的假单机。
	/// </summary>
	internal static StartRunLobby? OwnedLobby { get; private set; }
	internal static INetGameService? OwnedHost { get; private set; }

	/// <summary>本次会话是否由本模组的本地小队入口创建（跨大厅清理保留到对局结束）。</summary>
	internal static bool IsLocalHostSession { get; private set; }

	// ---- 「正在编辑哪个队员」（原版选人界面只认本机玩家，见 LocalPartyCharacterAssignPatch）----
	internal static ulong EditTargetNetId { get; private set; }

	internal static Color EditTargetTint => new Color(1f, 0.93f, 0.72f);

	private static Node? _screen;

	private static readonly MethodInfo? ChangeCharacterMethod = AccessTools.Method(typeof(StartRunLobby), "ChangeCharacter");

	internal static void BindScreen(Node screen)
	{
		_screen = screen;
	}

	internal static void BindOwnedScreen(Node screen)
	{
		if (!IsLocalRoom ||
			AccessTools.Field(screen.GetType(), "_lobby")?.GetValue(screen) is not StartRunLobby lobby ||
			!ReferenceEquals(lobby.NetService, OwnedHost)) return;
		if (!ReferenceEquals(Lobby, lobby)) Bind(lobby);
		BindScreen(screen);
		var panel = PartyCharSelect.PlayerRows(screen);
		if (panel == null) return;
		var rows = panel.GetNodeOrNull<Node>("Container");
		if (rows != null)
		{
			foreach (var child in rows.GetChildren(false))
				if (child is NRemoteLobbyPlayer row && !row.IsQueuedForDeletion())
					LocalPartyRowClickPatch.BindRow(row);
			RequestRowRelayout(rows, "owned host screen initialized");
		}
		if (panel.GetNodeOrNull<NInvitePlayersButton>("%InviteButton") is { } button)
			LocalPartyInviteVisibilityPatch.ForceShow(button);
	}

	internal static StartRunLobbyPlayer? GetEditTarget(StartRunLobby lobby)
	{
		int index = lobby.Players.FindIndex((StartRunLobbyPlayer p) => p.id == EditTargetNetId);
		if (index >= 0)
		{
			return lobby.Players[index];
		}
		return lobby.LocalPlayer;
	}

	// 诊断用：把"房间列表里到底有哪几行、每行绑的是谁、显示什么"打出来。
	// 出现"空白占位玩家"时，这一行能直接说明是行没绑上 id，还是原版没给它填名字/职业。
	internal static string DescribeRows()	{
		try
		{
			NRemoteLobbyPlayerContainer? container = PartyCharSelect.PlayerRows(_screen);
			if (container == null)
			{
				return "rows=<no container>";
			}
			Node? list = container.GetNodeOrNull<Node>("Container");
			if (list == null)
			{
				return "rows=<no list node>";
			}
			List<string> parts = new List<string>();
			foreach (Node child in list.GetChildren(false))
			{
				if (child is not NRemoteLobbyPlayer row)
				{
					parts.Add(child.Name.ToString());
					continue;
				}
				string name = row.GetNodeOrNull<Label>("%NameplateLabel")?.Text ?? "?";
				string character = row.GetNodeOrNull<Label>("%CharacterLabel")?.Text ?? "?";
				parts.Add($"row(id={row.PlayerId}, name='{name}', char='{character}', visible={row.Visible}, y={row.Position.Y:F0}, h={row.Size.Y:F0})");
			}
			return "rows=[" + string.Join(", ", parts) + "]";
		}
		catch (Exception ex)
		{
			return "rows=<error " + ex.Message + ">";
		}
	}

	/// <summary>
	/// 行高是异步量出来的（立绘/Spine 后到），容器在它还只有 0 高时就把下一行排好了 ——
	/// 两行于是叠在一起。用户 05:52：「添加新玩家后立刻切换角色，左上角房主的图标与名字和另一位重叠」。
	/// 日志取证：`row(id=1, y=52, h=68)` 与 `row(id=2, y=72, h=68)` —— 间距只有 20px，重叠 48px。
	/// 修法：把内层 Container 的 QueueSort 推到下一帧再跑一次（那时行已经有真实高度），
	/// 跑完再打一次行位置 —— "到底排没排开"在日志里一眼可见。
	/// </summary>
	internal static void RequestRowRelayout(Node? list, string reason)
	{
		if (list is not Container container || !GodotObject.IsInstanceValid(container))
		{
			return;
		}
		Callable.From((Action)delegate
		{
			try
			{
				if (!LocalPartyRoom.IsActive || !GodotObject.IsInstanceValid(container) || !container.IsInsideTree())
				{
					return;
				}
				// 先停抖动（它每帧写 Position，会把下面的排布又盖掉），再让容器按真实行高重排一次。
				CancelRowShakes();
				container.QueueSort();
				// 原版 FlowContainer 会在第 5 行自动换列，保留其字体和点击区域。
				if (container.GetParent().GetNodeOrNull<NInvitePlayersButton>("%InviteButton") is { } button)
					LocalPartyInviteVisibilityPatch.ForceShow(button);
				ModLog.Info($"[rows] relayout after {reason} → {DescribeRows()}", 1);
			}
			catch (Exception ex)
			{
				ModLog.Warn($"[rows] relayout failed after {reason}: {ex.Message}", 1);
			}
		}).CallDeferred();
	}

	internal static void RequestRowRelayoutFromScreen(string reason)
	{
		NRemoteLobbyPlayerContainer? container = PartyCharSelect.PlayerRows(_screen);
		RequestRowRelayout(container?.GetNodeOrNull<Node>("Container"), reason);
	}

	/// <summary>
	/// 停掉成员行的"换职业抖动"。反编译 <c>NRemoteLobbyPlayer</c>：
	/// <code>
	/// SetCharacter(c) { ... _originalPosition = base.Position; _shake = new ScreenPunchInstance(3f, 0.4f, 90f); }
	/// _Process(dt)   { if (_shake != null &amp;&amp; !_shake.IsDone) base.Position = _originalPosition + vector; }
	/// </code>
	/// 抖动期间它**每帧写 Position**，把容器排好的位置覆盖掉；抖动结束也不复位（只有 CancelShake 会）。
	///
	/// 用户 05:52 的截图就是这么来的：添加新玩家后**立刻**改职业，这时新行还没被容器排到位，
	/// 快照抓到的是排版前的值（52 / -363），之后 0.4 秒持续往那儿写，两行就永久叠在一起
	/// （我们一次指派会改**两行**：被指派的 + 把房主职业恢复回去的，所以两边都会抖）。
	/// 修法：改完职业立刻 CancelShake，再由 RequestRowRelayout 让容器按真实行高重排一次。
	/// </summary>
	internal static void CancelRowShakes()
	{
		try
		{
			NRemoteLobbyPlayerContainer? container = PartyCharSelect.PlayerRows(_screen);
			Node? list = container?.GetNodeOrNull<Node>("Container");
			if (list == null)
			{
				return;
			}
			foreach (Node child in list.GetChildren(false))
			{
				if (child is NRemoteLobbyPlayer row && GodotObject.IsInstanceValid(row))
				{
					row.CancelShake();
				}
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn("Could not cancel the lobby row shake: " + ex.Message, 1);
		}
	}

	internal static void SetEditTarget(ulong playerId)
	{
		EditTargetNetId = playerId;
		StartRunLobby? lobby = Lobby;
		if (lobby == null)
		{
			return;
		}
		StartRunLobbyPlayer? player = GetEditTarget(lobby);
		if (player != null)
		{
			SelectCharacterButton(player.Value.character);
		}
		// 切到谁，就把「准备(确认)」按钮按谁的状态唤回来（已准备→灰，未准备→可点）
		LocalPartyEmbarkPatch.RefreshEmbarkState(_screen);
	}

	// 让原版角色网格跳到这名成员当前职业（Select() 会走原版 SelectCharacter，用 Suppress 挡住改写）
	internal static void SelectCharacterButton(CharacterModel character)
	{
		if (_screen == null || !GodotObject.IsInstanceValid(_screen) || character == null)
		{
			return;
		}
		Node? container = PartyCharSelect.Container(_screen);
		if (container == null)
		{
			return;
		}
		PartyCharacterAssign.Suppress = true;
		try
		{
			foreach (Node child in container.GetChildren(false))
			{
				if (child is NCharacterSelectButton button && button.Character?.Id == character.Id)
				{
					button.Select();
					break;
				}
			}
		}
		catch (Exception ex)
		{
			ModLog.Warn($"Could not select the character button for {character.Id.Entry}: {ex.Message}", 1);
		}
		finally
		{
			PartyCharacterAssign.Suppress = false;
		}
	}

	// 高亮当前编辑对象所在的那一行（原版行节点，只改 modulate，不新增控件）
	internal static void RefreshRowHighlights(Node selected)
	{
		Node? parent = selected.GetParent();
		if (parent == null)
		{
			return;
		}
		foreach (Node child in parent.GetChildren(false))
		{
			if (child is NRemoteLobbyPlayer row)
			{
				row.Modulate = ((Node)row == selected) ? EditTargetTint : Colors.White;
			}
		}
	}

	internal static void ChangeCharacter(StartRunLobby lobby, ulong playerId, CharacterModel character)
	{
		if (ChangeCharacterMethod == null)
		{
			ModLog.Error("StartRunLobby.ChangeCharacter not found on this build.", 1);
			return;
		}
		try
		{
			ChangeCharacterMethod.Invoke(lobby, new object[3] { playerId, character, false });
		}
		catch (Exception ex)
		{
			ModLog.Error($"ChangeCharacter(id={playerId}) failed: {ex}", 1);
		}
	}

	// 原版 SetReady(bool) 只认 NetService.NetId（本机玩家），复刻它的三件事，只是换成指定成员：
	//   1) Players[i].isReady = ready
	//   2) LobbyListener.PlayerChanged(...) → 那一行显示"已准备"
	//   3) 全员就绪 → 原版私有 BeginRunForAllPlayersIfAllReady() → 开局
	internal static void SetReadyFor(StartRunLobby lobby, ulong playerId, bool ready)
	{
		int index = lobby.Players.FindIndex((StartRunLobbyPlayer p) => p.id == playerId);
		if (index < 0)
		{
			return;
		}
		StartRunLobbyPlayer player = lobby.Players[index];
		player.isReady = ready;
		lobby.Players[index] = player;
		try
		{
			lobby.LobbyListener?.PlayerChanged(player);
		}
		catch (Exception ex)
		{
			ModLog.Warn($"LobbyListener.PlayerChanged failed: {ex.Message}", 1);
		}
		ModLog.Info($"Local party member id={playerId} ready={ready}. Roster: {DescribeReadyState(lobby)}", 1);
		// 准备完立刻按"当前编辑对象"刷新准备按钮（否则按钮状态要等下次点角色卡才更新）
		LocalPartyEmbarkPatch.RefreshEmbarkState(_screen);
		TryBeginRunIfAllReady(lobby);
	}

	// 「准备」状态出问题时唯一可靠的证据：那一刻整个房间的 isReady 快照
	internal static string DescribeReadyState(StartRunLobby lobby)
	{
		return string.Join(", ", lobby.Players.Select((StartRunLobbyPlayer p) => $"id={p.id}:{p.character.Id.Entry}/ready={p.isReady}"));
	}

	internal static bool IsReady(StartRunLobby lobby, ulong playerId)
	{
		int index = lobby.Players.FindIndex((StartRunLobbyPlayer p) => p.id == playerId);
		return index >= 0 && lobby.Players[index].isReady;
	}

	private static readonly MethodInfo? BeginIfAllReadyMethod = AccessTools.Method(typeof(StartRunLobby), "BeginRunForAllPlayersIfAllReady");

	private static void TryBeginRunIfAllReady(StartRunLobby lobby)
	{
		if (BeginIfAllReadyMethod == null)
		{
			ModLog.Error("StartRunLobby.BeginRunForAllPlayersIfAllReady not found on this build.", 1);
			return;
		}
		try
		{
			BeginIfAllReadyMethod.Invoke(lobby, null);
		}
		catch (Exception ex)
		{
			ModLog.Error($"BeginRunForAllPlayersIfAllReady failed: {ex}", 1);
		}
	}

	internal static void Bind(StartRunLobby lobby)
	{
		if (!ReferenceEquals(lobby.NetService, OwnedHost)) return;
		Lobby = lobby;
		OwnedLobby = lobby;
		IsLocalHostSession = true;
		// 编辑对象默认是房主自己；如果上一次的目标已经不在这房间里了，也回落到自己
		if (lobby.Players.FindIndex((StartRunLobbyPlayer p) => p.id == EditTargetNetId) < 0)
		{
			EditTargetNetId = lobby.LocalPlayer.id;
		}
		ModLog.Info($"Bound local party lobby (players={lobby.Players.Count}, max={lobby.MaxAscension}, editTarget={EditTargetNetId}).", 1);
	}

	internal static void Reset()
	{
		Lobby = null;
		IsLocalRoom = false;
	}

	/// <summary>本模组入口开始创建 ENet 本地房时调用：开启一个跨大厅清理保留的本地小队会话。</summary>
	internal static void BeginHostSession(INetGameService host)
	{
		_screen = null;
		OwnedHost = host;
		Lobby = null;
		OwnedLobby = null;
		IsLocalRoom = true;
		IsLocalHostSession = true;
	}

	/// <summary>对局真正结束/回主菜单时清掉本次本地房身份；大厅 UI 清理不会动它。</summary>
	internal static void EndSession()
	{
		Reset();
		OwnedLobby = null;
		OwnedHost = null;
		IsLocalHostSession = false;
		SoloHostSubmenu = null;
		_screen = null;
	}

	internal static ulong NextPlayerId(StartRunLobby lobby)
	{
		ulong next = 1;
		foreach (StartRunLobbyPlayer player in lobby.Players)
		{
			if (player.id >= next)
			{
				next = player.id + 1;
			}
		}
		return next;
	}

	internal static bool AddMember(StartRunLobby lobby)
	{
		if (TryAddPlayer == null)
		{
			ModLog.Error("StartRunLobby.TryAddPlayerInFirstAvailableSlot not found on this build.", 1);
			return false;
		}
		if (!ReferenceEquals(lobby, Lobby) || lobby.Players.Count >= LocalPartyVanillaHostPatch.MaxPlayers)
		{
			return false;
		}
		try
		{
			StartRunLobbyPlayer local = lobby.LocalPlayer;
			ulong id = NextPlayerId(lobby);
			object? created = TryAddPlayer.Invoke(lobby, new object[5]
			{
				local.unlockState,
				lobby.MaxAscension,
				lobby.MaxAscension,
				local.isModded,
				id
			});
			if (created is not StartRunLobbyPlayer player)
			{
				ModLog.Warn("No free lobby slot left for another local party member.", 1);
				return false;
			}
			// 新成员默认成为编辑对象：行一出现就是高亮状态，接着点角色卡就是给他选
			EditTargetNetId = player.id;
			RaisePlayerConnected(lobby, player);
			SelectCharacterButton(player.character);
			ModLog.Info($"Added local party member id={player.id} slot={player.slotId}. {DescribeRows()}", 1);
			return true;
		}
		catch (Exception ex)
		{
			ModLog.Error($"Failed to add a local party member: {ex}", 1);
			return false;
		}
	}

	internal static bool RemoveMember(StartRunLobby lobby, ulong playerId)
	{
		int index = lobby.Players.FindIndex((StartRunLobbyPlayer p) => p.id == playerId);
		if (index < 0)
		{
			return false;
		}
		if (!ReferenceEquals(lobby, Lobby) || playerId == lobby.LocalPlayer.id || lobby.Players.Count <= 1)
		{
			return false;
		}
		try
		{
			StartRunLobbyPlayer removed = lobby.Players[index];
			lobby.Players.RemoveAt(index);
			try
			{
				lobby.InputSynchronizer.OnPlayerDisconnected(removed.id);
			}
			catch (Exception ex2)
			{
				ModLog.Warn($"InputSynchronizer.OnPlayerDisconnected failed: {ex2.Message}", 1);
			}
			RaisePlayerDisconnected(lobby, removed);
			if (EditTargetNetId == removed.id)
			{
				EditTargetNetId = lobby.LocalPlayer.id;
				SelectCharacterButton(lobby.LocalPlayer.character);
			}
			ModLog.Info($"Kicked local party member id={removed.id}. Roster: {DescribeReadyState(lobby)} {DescribeRows()}", 1);
			return true;
		}
		catch (Exception ex)
		{
			ModLog.Error($"Failed to kick a local party member: {ex}", 1);
			return false;
		}
	}

	private static void RaisePlayerConnected(StartRunLobby lobby, StartRunLobbyPlayer player)
	{
		// 原版 AddLocalHostPlayer 走两条路，缺一不可：
		//   LobbyListener.PlayerConnected(player)  → 界面（NCharacterSelectScreen→NRemoteLobbyPlayerContainer 长出一行）
		//   PlayerConnected 事件                   → 其它订阅者
		// 只发事件等于什么都没发生：NRemoteLobbyPlayerContainer.Initialize 里只遍历一次 lobby.Players，
		// 它从不订阅事件，全靠 LobbyListener 被点名。
		try
		{
			lobby.LobbyListener?.PlayerConnected(player);
		}
		catch (Exception ex)
		{
			ModLog.Error($"LobbyListener.PlayerConnected failed: {ex}", 1);
		}
		if (PlayerConnectedEvent?.GetValue(lobby) is Action<StartRunLobbyPlayer> handler)
		{
			handler(player);
		}
	}

	private static void RaisePlayerDisconnected(StartRunLobby lobby, StartRunLobbyPlayer player)
	{
		try
		{
			lobby.LobbyListener?.RemotePlayerDisconnected(player);
		}
		catch (Exception ex)
		{
			ModLog.Error($"LobbyListener.RemotePlayerDisconnected failed: {ex}", 1);
		}
		if (PlayerDisconnectedEvent?.GetValue(lobby) is Action<StartRunLobbyPlayer> handler)
		{
			handler(player);
		}
	}
}

// 「邀请」→「创建新角色」：拦掉 Steam 邀请，改成往房里加一个本地球员
[HarmonyPatch(typeof(NInvitePlayersButton), "Initialize")]
internal static class LocalPartyInviteInitPatch
{
	[HarmonyPostfix]
	private static void Postfix(NInvitePlayersButton __instance, StartRunLobby lobby)
	{
		if (!LocalPartyRoom.IsLocalRoom || lobby == null || !ReferenceEquals(lobby.NetService, LocalPartyRoom.OwnedHost))
		{
			return;
		}
		LocalPartyRoom.Bind(lobby);
		// 原版 Initialize() 里第一件事就是 UpdateVisibility()，那时还没有任何东西告诉它
		// "这是本地小队房"，容器被 SupportsInviteDialog(None)=false 关掉了；之后没人再调它。
		// 绑完之后重算一次，才会走到下面那个强制显示的 postfix。
		LocalPartyInviteVisibilityPatch.ForceShow(__instance);
	}
}

[HarmonyPatch(typeof(NInvitePlayersButton), "OnRelease")]
internal static class LocalPartyInviteButtonPatch
{
	[HarmonyPrefix]
	private static bool Prefix(NInvitePlayersButton __instance)
	{
		if (!LocalPartyRoom.IsActive || LocalPartyRoom.Lobby == null)
		{
			return true;
		}
		ModLog.Info($"[invite] click received. players={LocalPartyRoom.Lobby.Players.Count} {LocalPartyRoom.DescribeRows()}", 1);
		bool added = LocalPartyRoom.AddMember(LocalPartyRoom.Lobby);
		ModLog.Info($"[invite] AddMember → {added}. players={LocalPartyRoom.Lobby.Players.Count} {LocalPartyRoom.DescribeRows()}", 1);
		return false;
	}
}

// 原版 UpdateVisibility 里写着：_container.Visible = PlatformUtil.SupportsInviteDialog(平台)，
// 我们的 ENet 本地房平台是 None → 邀请按钮整个容器被隐藏（这就是"按钮没了"的原因）。
// 本地小队房里强制显示，并把文案换成"创建新角色"。
[HarmonyPatch(typeof(NInvitePlayersButton), "UpdateVisibility")]
internal static class LocalPartyInviteVisibilityPatch
{
	private static readonly FieldInfo? ContainerField = AccessTools.Field(typeof(NInvitePlayersButton), "_container");

	[HarmonyPostfix]
	private static void Postfix(NInvitePlayersButton __instance)
	{
		ForceShow(__instance);
	}

	// 供 Initialize 的 postfix 直接调用：不等下一次 UpdateVisibility，当场显示出来。
	internal static void ForceShow(NInvitePlayersButton button)
	{
		if (!LocalPartyRoom.IsActive)
		{
			return;
		}
		if (ContainerField?.GetValue(button) is not Control container)
		{
			return;
		}
		container.Visible = LocalPartyRoom.Lobby!.Players.Count < LocalPartyVanillaHostPatch.MaxPlayers;
		Retitle(container);
	}

	private static void Retitle(Node node)
	{
		foreach (Node child in node.GetChildren(false))
		{
			if (child is Label label)
			{
				label.Text = "创建新角色 / Create character";
				return;
			}
			Retitle(child);
		}
	}
}

// 每次容器"长出一行 / 删掉一行"都记录一次 —— 空白行槽到底是哪一步产生的，看这个最直接。
// 0.114 事实：NRemoteLobbyPlayerContainer.OnPlayerConnected 里
//   `_container.AddChildSafely(row)` + `_container.MoveChildSafely(_inviteButton.GetParent(), 末尾)`
// 也就是说行和内层 Container 的顺序/层级一变，视觉上就会出现"空出一行"。
[HarmonyPatch(typeof(NRemoteLobbyPlayerContainer), "OnPlayerConnected")]
internal static class LocalPartyRowAddedTracePatch
{
	[HarmonyPostfix]
	private static void Postfix(NRemoteLobbyPlayerContainer __instance, StartRunLobbyPlayer player)
	{
		if (LocalPartyRoom.IsActive)
		{
			ModLog.Info($"[rows] +id={player.id} after connect → {LocalPartyRoom.DescribeRows()}", 1);
			// 新行加进来时它自己还没量出高度，容器按 0 高把后面的行排了 → 两行重叠。
			// 推到下一帧再排一次。
			LocalPartyRoom.RequestRowRelayout(__instance.GetNodeOrNull<Node>("Container"), "a row was added");
		}
	}
}

[HarmonyPatch(typeof(NRemoteLobbyPlayerContainer), "OnPlayerDisconnected")]
internal static class LocalPartyRowRemovedTracePatch
{
	[HarmonyPostfix]
	private static void Postfix(NRemoteLobbyPlayerContainer __instance, StartRunLobbyPlayer player)
	{
		if (LocalPartyRoom.IsActive)
		{
			ModLog.Info($"[rows] -id={player.id} after disconnect → {LocalPartyRoom.DescribeRows()}", 1);
			LocalPartyRoom.RequestRowRelayout(__instance.GetNodeOrNull<Node>("Container"), "a row was removed");
		}
	}
}

// 退房（原版 OnSubmenuClosed → lobby.CleanUp）时把我们手上的引用也放掉，
// 否则退回模式选择后 IsLocalRoom 还是 true，下一次点「邀请」会往一个已清理的房里加人。
[HarmonyPatch(typeof(StartRunLobby), "CleanUp")]
internal static class LocalPartyLobbyCleanUpPatch
{
	[HarmonyPostfix]
	private static void Postfix(StartRunLobby __instance)
	{
		if (ReferenceEquals(__instance, LocalPartyRoom.Lobby))
		{
			LocalPartyRoom.Reset();
		}
	}
}

// 每一行末尾挂一个 ✕。
//
// 注意：行不是容器的直接子节点 —— NRemoteLobbyPlayerContainer.OnPlayerConnected 里
// 是 `_container.AddChildSafely(row)`，_container = GetNode<Container>("Container")，
// 所以在容器上遍历直接子节点永远找不到行（这就是上一版 ✕ 从来没挂上的原因）。
// 改成挂在行自己的 _Ready 上：__instance 就是那一行，不存在层级问题。
[HarmonyPatch(typeof(NRemoteLobbyPlayer), "_Ready")]
internal static class LocalPartyKickButtonPatch
{
	[HarmonyPostfix]
	private static void Postfix(NRemoteLobbyPlayer __instance)
	{
		if (!LocalPartyRoom.IsActive || LocalPartyRoom.Lobby == null || !GodotObject.IsInstanceValid(__instance))
		{
			return;
		}
		ulong playerId = __instance.PlayerId;
		if (playerId == LocalPartyRoom.Lobby.LocalPlayer.id)
		{
			return;
		}
		Control row = __instance;
		if (row.GetNodeOrNull<Button>("LocalPartyKick") != null)
		{
			return;
		}
		Button kick = new Button
		{
			Name = "LocalPartyKick",
			Text = "✕",
			CustomMinimumSize = new Vector2(30f, 30f),
			TooltipText = "踢出这名角色",
			FocusMode = Control.FocusModeEnum.None
		};
		kick.SetAnchorsPreset(LayoutPreset.TopRight);
		kick.OffsetLeft = -34f;
		kick.OffsetTop = 2f;
		kick.OffsetRight = -4f;
		kick.OffsetBottom = 32f;
		kick.Pressed += delegate
		{
			StartRunLobby? lobby = LocalPartyRoom.Lobby;
			if (lobby != null)
			{
				LocalPartyRoom.RemoveMember(lobby, playerId);
				LocalPartyRoom.RefreshRowHighlights(row);
			}
		};
		row.AddChild(kick, false, InternalMode.Front);
	}
}

// 开局：房间/选角色全走原版，点开始时转成单机扩人（假 peer 进不了网络动作队列）
[HarmonyPatch(typeof(NGame), "StartNewMultiplayerRun")]
internal static class LocalPartyStartRunPatch
{
	[HarmonyPrefix]
	private static bool Prefix(NGame __instance, List<Player> players, StartRunLobby lobby, bool shouldSave,
		IReadOnlyList<ActModel> acts, IReadOnlyList<ModifierModel> modifiers, string seed, int ascensionLevel,
		DateTimeOffset? dailyTime, ref Task<RunState> __result)
	{
		// 不用 IsActive：它同时要求 Lobby != null，而大厅清理可能已经先于开局回调发生。
		// 用 OwnedLobby 身份只认“我们亲手建的这一间房”，别的原版/Steam 多人房即使同时存在也绝不误伤。
		if (lobby == null || players.Count == 0 || !ReferenceEquals(lobby, LocalPartyRoom.OwnedLobby))
		{
			return true;
		}
		GameMode gameMode = lobby.GameMode;
		bool isCustom = lobby.IsCustom;
		List<CharacterModel> characters = players.Select((Player p) => p.Character).ToList();
		List<string> names = characters.Select((CharacterModel c, int i) => $"P{i + 1}").ToList();
		ModLog.Info($"Room start diverted to the local singleplayer party: {string.Join(", ", characters.Select((CharacterModel c) => ((AbstractModel)c).Id.Entry))}", 1);
		if (gameMode != GameMode.Daily)
			PartyController.ConfigureNextParty(characters, names);
		LocalPartyRoom.Reset();
		// 单机开局要一个"正统房主"当 leader：用 socket 房主那名玩家，别赌 players[0] 的顺序
		Player leader = players.FirstOrDefault((Player p) => p.NetId == lobby.NetService.NetId) ?? players[0];
		if (gameMode == GameMode.Daily)
			PartyController.ConfigureNextDailyParty(new[] { leader }.Concat(players.Where(p => !ReferenceEquals(p, leader))).ToArray(), names);
		__result = StartSingleplayer(__instance, leader, shouldSave, acts, modifiers, seed, gameMode, isCustom, ascensionLevel, dailyTime);
		return false;
	}

	private static async Task<RunState> StartSingleplayer(NGame game, Player leader, bool shouldSave,
		IReadOnlyList<ActModel> acts, IReadOnlyList<ModifierModel> modifiers, string seed, GameMode gameMode,
		bool isCustom, int ascensionLevel, DateTimeOffset? dailyTime)
	{
		return await game.StartNewSingleplayerRun(leader, shouldSave, acts, modifiers, seed, gameMode, isCustom, ascensionLevel, dailyTime);
	}
}
