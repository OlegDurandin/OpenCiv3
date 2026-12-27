using Godot;
using C7GameData;
using C7Engine;
using C7.Textures;
using static Localization;

// A container for all the diplomacy-related screens that aren't simple popups.
public partial class Diplomacy : CenterContainer {
	[Export]
	public PopupOverlay popupOverlay;

	private Control screen;

	internal bool CloseDealPanel() => screen switch {
		DealScreen deal => deal.ClosePanel(),
		ProposalScreen offer => offer.ClosePanel(),
		_ => false
	};

	public override void _Ready() {
		this.Hide();
		Hidden += () => { new MsgDiplomacyCompleted().send(); };
	}

	// Keep the container visible between replies. Hiding it signals the
	// end of negotiations and lets the AI continue its turn.
	private void ShowScreen(Control next) {
		if (screen != null) {
			RemoveChild(screen);
			screen.QueueFree();
		}
		screen = next;
		AddChild(screen);
		Show();
	}

	private static void PlayMusic(ID humanPlayer, ID opponentPlayer) {
		Player human = EngineStorage.gameData.players.Find(p => p.id == humanPlayer);
		Player opponent = EngineStorage.gameData.players.Find(p => p.id == opponentPlayer);
		if (human == null || opponent == null) return;
		GlobalAudio.manager.PlayDiplomacyMusic(opponent.EraIndex(), opponent.civilization.cultureGroup?.name,
			PlayerRelationship.AtWar(human, opponent));
	}

	public void ShowProposal(MsgShowTradeOffer proposal) {
		PlayMusic(proposal.humanPlayer.id, proposal.aiPlayer.id);
		ShowScreen(new ProposalScreen(proposal));
	}

	// Accepting an incoming proposal and submitting edited terms must
	// use the same valuation and transfer both sides in the same order.
	public static bool TryExecuteDeal(GameData data, Player human, Player opponent, TradeOffer humanGives, TradeOffer humanWants) {
		if (!opponent.WouldAcceptDealFrom(data, human, humanGives, humanWants)) return false;
		opponent.ExecuteDeal(data, human, humanGives, humanWants);
		return true;
	}

	public void ShowDealScreenForPlayer(ID humanPlayer, ID opponentPlayer) {
		ShowDealScreenForPlayer(humanPlayer, opponentPlayer, new TradeOffer(), new TradeOffer());
	}

	public void ShowDealScreenForPlayer(ID humanPlayer, ID opponentPlayer, TradeOffer humanGives, TradeOffer humanWants) {
		PlayMusic(humanPlayer, opponentPlayer);
		ShowScreen(new DealScreen(humanPlayer, opponentPlayer, humanGives, humanWants));
	}

	public void ShowTalkScreenForPlayer(ID humanPlayer, ID opponentPlayer, bool afterDeal = false, string reply = null) {
		GameData gd = EngineStorage.gameData;

		Player opponent = gd.players.Find(x => x.id == opponentPlayer);
		Player human = gd.players.Find(x => x.id == humanPlayer);
		if (!opponent.WillAcceptCommunicationFrom(human, gd.turn)) {
			Hide();
			new MsgRefuseContact(opponentPlayer).send();
			return;
		}

		PlayMusic(humanPlayer, opponentPlayer);
		ShowScreen(new TalkScreen(humanPlayer, opponentPlayer, afterDeal, reply));
	}

	// The name of the opponent's civilization and how its leader feels about
	// us, like "Rome (Cautious)".
	public static string CivNameWithAttitude(Player opponent, Player human, GameData gameData) {
		Attitude.Band band = Attitude.Of(opponent, human, gameData);
		return TrFormat("{0} ({1})", TrName(opponent.civilization.name), Localization.Tr(AttitudeLabel(band)));
	}

	// The name of an agreement, like "Military Alliance against Rome".
	public static string AgreementLabel(TradeOffer agreement) {
		if (agreement.rightOfPassage) {
			return Localization.Tr("Right of Passage");
		}
		if (agreement.mutualProtection) {
			return Localization.Tr("Mutual Protection Pact");
		}
		if (agreement.allianceAgainst != null) {
			return TrFormat("Military Alliance against {0}", TrName(agreement.allianceAgainst.civilization.name));
		}
		if (agreement.embargoAgainst != null) {
			return TrFormat("Trade Embargo against {0}", TrName(agreement.embargoAgainst.civilization.name));
		}
		return Localization.Tr("Agreement");
	}

	private static string AttitudeLabel(Attitude.Band band) => band switch {
		Attitude.Band.Gracious => "Gracious",
		Attitude.Band.Polite => "Polite",
		Attitude.Band.Cautious => "Cautious",
		Attitude.Band.Annoyed => "Annoyed",
		_ => "Furious",
	};

	internal static readonly Color ReplyLink = new("132fc7");

	// The initial offer and counteroffer use the same area below the trade table.
	internal static VBoxContainer AddReplyList(Control parent) {
		var scroll = new ScrollContainer {
			Position = new Vector2(304, 563), Size = new Vector2(424, 132),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		// Four full-width replies share 132 px. Leave room for wrapping
		// before scrolling becomes necessary in longer translations.
		if (TouchUI.Enabled) TouchUI.SetRowHeight(scroll, 25);
		parent.AddChild(scroll);
		var answers = new VBoxContainer {
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			CustomMinimumSize = new Vector2(0, TouchUI.Enabled ? 132 : 116),
			Alignment = TouchUI.Enabled ? BoxContainer.AlignmentMode.Center : BoxContainer.AlignmentMode.End,
		};
		answers.AddThemeConstantOverride("separation", 0);
		scroll.AddChild(answers);
		return answers;
	}

	internal static Button AddReply(Control parent, string text, System.Action action) {
		var reply = new Button {
			Text = text, Flat = true, Alignment = HorizontalAlignment.Left,
			AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		// The replies share the height: three get 44 units each.
		if (TouchUI.Enabled) reply.SizeFlagsVertical = SizeFlags.ExpandFill;
		reply.AddThemeFontSizeOverride("font_size", 14);
		reply.AddThemeColorOverride("font_color", Colors.Black);
		reply.AddThemeColorOverride("font_disabled_color", new Color("786e5e"));
		reply.AddThemeColorOverride("font_hover_color", ReplyLink);
		reply.AddThemeColorOverride("font_focus_color", ReplyLink);
		reply.AddThemeColorOverride("font_pressed_color", ReplyLink);
		foreach (string state in new[] { "normal", "hover", "pressed", "focus", "disabled" }) {
			reply.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
		}
		reply.Pressed += action;
		parent.AddChild(reply);
		return reply;
	}

	public void AddPortrait(TextureRect node, Player player, Player human, GameData gameData) {
		if (C7Settings.UseStandaloneMode()) {
			// Standalone's leader sheet only contains placeholder text.
			var paper = Popup.CreateBackground(200, 240);
			paper.Position = new Vector2(411, 59);
			node.AddChild(paper);
			var seal = new StyleBoxFlat {
				BgColor = TextureLoader.LoadColor(player.GetPlayerColor()).Darkened(0.35f),
				BorderColor = new Color("cda557"),
			};
			seal.SetBorderWidthAll(3);
			seal.SetCornerRadiusAll(51);
			string civName = TrName(player.civilization.name);
			var initial = new Label {
				Text = string.IsNullOrEmpty(civName) ? "?" : civName[..1],
				Position = new(49, 39), Size = new(102, 102),
				HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
			};
			initial.AddThemeStyleboxOverride("normal", seal);
			initial.AddThemeFontSizeOverride("font_size", 50);
			initial.AddThemeColorOverride("font_color", new Color("fff5d8"));
			paper.AddChild(initial);
			var name = new Label {
				Text = LeaderWithTitle(player.civilization), AutowrapMode = TextServer.AutowrapMode.WordSmart,
				Position = new(8, 151), Size = new(184, 70), HorizontalAlignment = HorizontalAlignment.Center,
			};
			name.AddThemeFontSizeOverride("font_size", 19);
			paper.AddChild(name);
			return;
		}
		TextureRect portrait = LeaderHead.DiplomaticPortrait(player, human, gameData);
		portrait.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
		portrait.Position = new Vector2(411, 59);
		portrait.Size = new Vector2(200, 240);
		portrait.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
		portrait.MouseFilter = MouseFilterEnum.Ignore;
		node.AddChild(portrait);
	}

	public void AddLeaderHeadAndLabel(TextureRect node, Player player, Player human, GameData gameData, Theme fontTheme) {
		AddPortrait(node, player, human, gameData);
		string civNameText = CivNameWithAttitude(player, human, gameData);
		Label civName = new();
		civName.SetPosition(new Vector2(0, 330));
		node.AddChild(civName);
		civName.Theme = fontTheme;
		civName.SetTextAndCenterLabel(civNameText);
	}
}
