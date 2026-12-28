using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.sts2.Core.Nodes.TopBar;
using MegaCrit.Sts2.Core.Runs;

namespace OnePersonManyCharacters;

// 卡牌投影：把**其他队员**的手牌缩成小牌投影在头像条下面。
//
// 做法照抄工坊 ShowPlayerHandCards（反编译见 `_decompile\mods\ShowPlayerHandCards`，
// 说明见 `docs\REF-TEAMMATE-VIEW.md` B 节）：`NCard.Create(model)` + 缩放 + 鼠标穿透 +
// 按手牌内容变化重建，不用自绘、不碰原版手牌节点。
//
// 和数据源的差别：那边订阅 `CardPile.ContentsChanged`，这里用轮询里已有的 33ms 心跳，
// 每拍算一个"内容指纹"（牌 id + 是否升级），变了才重建 —— 少一套订阅生命周期，代价可以忽略。
internal static class PartyHandProjection
{
	private const float CardScale = 0.38f;
	private const float StripGap = 14f;
	private const int MaxCardsShown = 10;

	// 用户实测（v0.23.1 截图）：整条投影压在**屏幕左边缘外**，第一张牌被切掉。
	// v0.23.2 用"左边缘至少 32px"兜住；v0.23.3 起改成按**左上角人物头像的左边缘**对齐（用户 05:17 指定），
	// 只保留"右边缘不许出屏"这一侧夹取。
	private const float EdgePadding = 32f;

	// 对齐之后用户还要"再往右一点"，就这一个小量（想再挪只改这里）。
	private const float AnchorNudge = 8f;

	private static readonly Dictionary<ulong, Strip> Strips = new Dictionary<ulong, Strip>();

	private sealed class Strip
	{
		public Control Root = null!;

		public readonly List<NCard> Cards = new List<NCard>();

		public string Key = "";

		// 用户 06:22 的帧耗探针：projection 单项 4–16ms，占满整个 60fps 帧预算。
		// 原因是每 33ms 都无条件写一次 GlobalPosition / Visible —— 每次都会让 Godot 走一遍
		// transform 变更通知，下面挂着的 10 张 NCard 全部跟着重算。值没变就别写。
		public Vector2 LastPosition;

		public bool HasPosition;

		public bool LastVisible;
	}

	// 用户 06:22 的帧耗实测：projection 单项 4–16ms，占满整个 60fps 帧预算（其后再看探针已移除）。
	// 原因是每 33ms 都无条件写一次 GlobalPosition / Visible —— 每次都会让 Godot 走一遍
	// transform 变更通知，下面挂着的 10 张 NCard 全部跟着重算。值没变就别写（见 Strip.LastPosition）。
	internal static void Reset()
	{
		foreach (Strip strip in Strips.Values)
		{
			if (GodotObject.IsInstanceValid(strip.Root))
			{
				strip.Root.QueueFreeSafely();
			}
		}
		Strips.Clear();
	}

	internal static void Sync(RunState? runState)
	{
		if (PartyModConfig.HideTeammateHands)
		{
			// 每次 Sync 读取 BaseLib 设置的实时静态值：切换后立即隐藏/恢复，不再创建或刷新已隐藏的小牌投影。
			HideAll();
			return;
		}
		if (!PartyController.Active || runState == null || !CombatManager.Instance.IsInProgress)
		{
			HideAll();
			return;
		}
		Node? parent = NRun.Instance?.GlobalUi;
		if (parent == null || !GodotObject.IsInstanceValid(parent))
		{
			return;
		}
		// 用户实测（v0.16.0 截图）：拿"整条头像容器的底边"算起点会掉到屏幕很下面 —— 容器的 Size
		// 是撑开的，底边不在血条下面。改成**可见头像格自己的底边**+6px，正好在血条那一行下面。
		NMultiplayerPlayerState? anchorCell = VisibleCell();
		Control? portrait = TopBarPortrait();
		Vector2 viewport = parent.GetViewport().GetVisibleRect().Size;
		Vector2 start;
		if (anchorCell != null || portrait != null)
		{
			// 兜底纵向位置：拿不到头像时用当初的"血条下沿 +6"。
			float fallbackTop = 240f;
			if (anchorCell != null)
			{
				float h = Math.Max(anchorCell.Size.Y, 88f);
				fallbackTop = anchorCell.GlobalPosition.Y + h + 6f;
			}
			// 用户 06:15：**X 只做对齐，Y 取"屏幕中心线"与"人物头像"的中间值**。
			float portraitMiddle = (portrait != null)
				? portrait.GlobalPosition.Y + portrait.Size.Y * 0.5f
				: fallbackTop;
			float startY = (viewport.Y * 0.5f + portraitMiddle) * 0.5f;
			float startX = ClampStartX(AnchorLeft(portrait), viewport.X, StripWidth(MaxCardsShown));
			start = new Vector2(startX, startY);
		}
		else
		{
			start = new Vector2(EdgePadding + AnchorNudge, 340f);
		}
		float y = 0f;
		ulong? me = LocalContext.NetId;
		foreach (Player player in runState.Players)
		{
			if (player.NetId == me.GetValueOrDefault() || player.Creature.IsDead)
			{
				continue;
			}
			IReadOnlyList<CardModel> hand = CardsOf(player);
			if (hand.Count == 0)
			{
				continue;
			}
			Strip strip = EnsureStrip(parent, player.NetId);
			// 每条投影按**自己那一把牌**的宽度再夹一次：手牌越多越宽，不能一律用最大值算。
			float stripX = ClampStartX(start.X, viewport.X, StripWidth(hand.Count));
			Vector2 target = new Vector2(stripX, start.Y + y);
			// 只在真的变了才写（写一次 = 整条投影的 transform 通知 + 10 张子牌重算）
			if (!strip.HasPosition || (strip.LastPosition - target).LengthSquared() > 0.25f)
			{
				((Control)strip.Root).GlobalPosition = target;
				strip.LastPosition = target;
				strip.HasPosition = true;
			}
			if (!((CanvasItem)strip.Root).Visible)
			{
				((CanvasItem)strip.Root).Visible = true;
				strip.LastVisible = true;
			}
			Refresh(strip, hand);
			y += 360f * CardScale + 18f;
		}
		foreach (KeyValuePair<ulong, Strip> pair in Strips)
		{
			bool stillShown = runState.GetPlayer(pair.Key) is Player owner && owner.NetId != me.GetValueOrDefault() && !owner.Creature.IsDead && CardsOf(owner).Count > 0;
			if (!stillShown && GodotObject.IsInstanceValid(pair.Value.Root) && ((CanvasItem)pair.Value.Root).Visible)
			{
				((CanvasItem)pair.Value.Root).Visible = false;
				pair.Value.LastVisible = false;
			}
		}
	}

	private static void HideAll()
	{
		foreach (Strip strip in Strips.Values)
		{
			if (GodotObject.IsInstanceValid(strip.Root))
			{
				((CanvasItem)strip.Root).Visible = false;
			}
		}
	}

	/// <summary>一条投影（n 张小牌横排）的像素宽度；牌宽/间距跟 <see cref="Refresh"/> 里同一套常量。</summary>
	private static float StripWidth(int cards)
	{
		if (cards <= 0)
		{
			return 0f;
		}
		int shown = Math.Min(cards, MaxCardsShown);
		return shown * (250f * CardScale + StripGap) - StripGap;
	}

	/// <summary>
	/// 横向起点：**左上角人物头像的左边缘**（用户 05:17 指定：最左边那张牌的边要跟头像左边缘对齐），
	/// 再右移 <see cref="AnchorNudge"/>。拿不到顶栏头像就退回头像格左边缘，再退到视口左边距。
	/// 用户 06:15 补充：**X 只做对齐**，Y 另算（屏幕中心线与头像的中间值）。
	/// </summary>
	private static float AnchorLeft(Control? portrait)
	{
		if (portrait != null)
		{
			return portrait.GlobalPosition.X + AnchorNudge;
		}
		NMultiplayerPlayerState? cell = VisibleCell();
		if (cell != null)
		{
			return cell.GlobalPosition.X + AnchorNudge;
		}
		return EdgePadding + AnchorNudge;
	}

	private static Control? TopBarPortrait()
	{
		NGlobalUi? ui = NRun.Instance?.GlobalUi;
		if (ui == null || !GodotObject.IsInstanceValid(ui))
		{
			return null;
		}
		NTopBar? bar = ui.TopBar;
		if (bar == null || !GodotObject.IsInstanceValid(bar))
		{
			return null;
		}
		NTopBarPortrait? portrait = bar.Portrait;
		return (portrait != null && GodotObject.IsInstanceValid(portrait)) ? portrait : null;
	}

	/// <summary>
	/// 把整条投影夹进视口：**只拦右侧**（左边对齐头像，不再强制 32px，否则会破坏对齐）。
	/// 牌比视口还宽时回到 0（最不坏的位置，剩下的交给裁切）。
	/// </summary>
	private static float ClampStartX(float desired, float viewportWidth, float stripWidth)
	{
		float maxStart = viewportWidth - EdgePadding - stripWidth;
		float clamped = (maxStart <= 0f) ? 0f : Math.Min(desired, maxStart);
		if (Math.Abs(clamped - desired) > 0.5f && clamped != _lastClampNote)
		{
			_lastClampNote = clamped;
			ModLog.Info($"Hand projection: x {desired:0.#} → {clamped:0.#} (viewport {viewportWidth:0.#}, strip {stripWidth:0.#}).", 1);
		}
		return clamped;
	}

	// 只在"夹的位置变了"的日志一次，避免每帧刷屏
	private static float _lastClampNote = float.NaN;

	private static NMultiplayerPlayerState? VisibleCell()
	{
		NMultiplayerPlayerStateContainer? container = NRun.Instance?.GlobalUi?.MultiplayerPlayerContainer;
		if (container == null || !GodotObject.IsInstanceValid(container))
		{
			return null;
		}
		foreach (Node child in container.GetChildren(false))
		{
			if (child is NMultiplayerPlayerState state && GodotObject.IsInstanceValid(state) && ((CanvasItem)state).Visible)
			{
				return state;
			}
		}
		return null;
	}

	private static Strip EnsureStrip(Node parent, ulong netId)
	{
		if (Strips.TryGetValue(netId, out Strip? existing) && GodotObject.IsInstanceValid(existing.Root))
		{
			return existing;
		}
		Control root = new Control
		{
			Name = "OPMCHandProjection_" + netId,
			MouseFilter = MouseFilterEnum.Ignore
		};
		parent.AddChildSafely(root);
		Strip strip = new Strip { Root = root };
		Strips[netId] = strip;
		return strip;
	}

	private static void Refresh(Strip strip, IReadOnlyList<CardModel> hand)
	{
		string key = KeyOf(hand);
		if (key == strip.Key)
		{
			return;
		}
		strip.Key = key;
		strip.Root.QueueRedraw();
		foreach (NCard card in strip.Cards)
		{
			if (GodotObject.IsInstanceValid(card))
			{
				card.QueueFreeSafely();
			}
		}
		strip.Cards.Clear();
		int shown = Math.Min(hand.Count, MaxCardsShown);
		float width = 0f;
		for (int i = 0; i < shown; i++)
		{
			NCard card = NCard.Create(hand[i], (ModelVisibility)1);
			card.Scale = Vector2.One * CardScale;
			card.MouseFilter = MouseFilterEnum.Ignore;
			strip.Root.AddChildSafely(card);
			card.Position = new Vector2(width, 0f);
			card.UpdateVisuals(PileType.Hand, (CardPreviewMode)1);
			strip.Cards.Add(card);
			width += 250f * CardScale + StripGap;
		}
		((Control)strip.Root).Size = new Vector2(width, 360f * CardScale);
	}

	private static string KeyOf(IReadOnlyList<CardModel> hand)
	{
		StringBuilder builder = new StringBuilder();
		foreach (CardModel card in hand)
		{
			builder.Append(((AbstractModel)card).Id.Entry).Append(card.IsUpgraded ? "+" : "").Append('|');
		}
		return builder.ToString();
	}

	private static IReadOnlyList<CardModel> CardsOf(Player player)
	{
		try
		{
			CardPile? pile = PileType.Hand.GetPile(player);
			if (pile == null)
			{
				return Array.Empty<CardModel>();
			}
			return pile.Cards;
		}
		catch
		{
			return Array.Empty<CardModel>();
		}
	}
}
