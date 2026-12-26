using System;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

public partial class DealScreen {
	private (TradeOffer human, TradeOffer opponent)? savedTerms;
	private ColorRect panel;

	internal bool ClosePanel() {
		if (panel == null) return false;
		panel.QueueFree();
		panel = null;
		return true;
	}

	private VBoxContainer Sheet(int width, int height) => Sheet(this, width, height, out panel);

	internal static VBoxContainer Sheet(Control owner, int width, int height, out ColorRect panel) {
		panel = new ColorRect { Color = new Color(0, 0, 0, .56f) };
		owner.AddChild(panel);
		panel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var paper = Popup.CreateBackground(width, height);
		panel.AddChild(paper);
		paper.Position = new Vector2((1024 - width) / 2, (768 - height) / 2);
		var content = new VBoxContainer { Position = new Vector2(18, 16), Size = new Vector2(width - 36, height - 32) };
		paper.AddChild(content);
		content.AddThemeConstantOverride("separation", 8);
		return content;
	}

	internal static Button Key(Control row, string text, Action tap) {
		var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 52),
			SizeFlagsHorizontal = SizeFlags.ExpandFill };
		button.AddThemeFontSizeOverride("font_size", 18);
		var face = new StyleBoxFlat { BgColor = new Color("f5e9c9"), BorderColor = new Color("aa9162"),
			BorderWidthTop = 1, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthBottom = 2 };
		button.AddThemeStyleboxOverride("normal", face);
		button.AddThemeColorOverride("font_color", new Color("382b18"));
		var pressed = (StyleBoxFlat)face.Duplicate();
		pressed.BgColor = new Color("b1d7cd");
		button.AddThemeStyleboxOverride("pressed", pressed);
		button.AddThemeStyleboxOverride("hover", pressed);
		button.AddThemeColorOverride("font_hover_color", new Color("083d36"));
		button.AddThemeColorOverride("font_pressed_color", new Color("083d36"));
		button.AddThemeStyleboxOverride("disabled", new StyleBoxFlat { BgColor = new Color("e1d7bc") });
		button.AddThemeColorOverride("font_disabled_color", new Color("796f5c"));
		button.Pressed += tap;
		row.AddChild(button);
		return button;
	}

	internal static Label Caption(Control parent, string text, int size = 19) {
		var label = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
		label.AddThemeFontSizeOverride("font_size", size);
		label.AddThemeColorOverride("font_color", new Color("403117"));
		parent.AddChild(label);
		return label;
	}

	internal void EditGold(Node from, int current, int max, bool perTurn, Action<int> apply) {
		if (panel != null) return;
		var entry = new TouchGold(current, max);
		int turns = Trade.DealDuration(EngineStorage.gameData);
		var body = Sheet(510, 446);
		string side = from == humanTree || from == humanOfferUi ? Tr("We Offer") : Tr("We Want");
		Caption(body, side + "  ·  " + (perTurn ? Tr("Gold per turn") : Tr("Gold")));
		var amount = Caption(body, "", 28);
		var hint = Caption(body, "", 16);
		var grid = new GridContainer { Columns = 4 };
		body.AddChild(grid);
		Button commit = null;
		void Refresh() {
			amount.Text = $"{entry.Amount}  /  {entry.Limit}";
			hint.Text = !entry.Valid ? Tr("Amount exceeds available gold")
				: perTurn ? TrFormat("{0} turns · {1} gold in total", turns, turns * entry.Amount)
				: Tr("One-time payment");
			hint.AddThemeColorOverride("font_color", new Color(entry.Valid ? "07585b" : "9f2617"));
			commit.Disabled = !entry.Valid || entry.Amount == current;
			commit.Text = entry.Amount == 0 && current > 0 ? Tr("Remove") : Tr("Apply");
		}
		void Add(string text, Action change) => Key(grid, text, () => { change(); Refresh(); });
		for (int i = 1; i <= 9; i++) {
			int digit = i;
			Add(i.ToString(), () => entry.Digit(digit));
			if (i == 3) Add("−1", () => entry.Choose(entry.Amount - 1));
			if (i == 6) Add("+1", () => entry.Choose(entry.Amount + 1));
			if (i == 9) Add("+10", () => entry.Choose(entry.Amount + 10));
		}
		Add("C", () => entry.Choose(0));
		Add("0", () => entry.Digit(0));
		Add("←", entry.Erase);
		Add(Tr("Max"), () => entry.Choose(entry.Limit));
		var footer = new HBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkEnd | SizeFlags.Expand };
		body.AddChild(footer);
		Key(footer, Tr("Cancel"), () => ClosePanel());
		commit = Key(footer, "", () => {
			if (entry.Valid && ClosePanel()) apply((int)entry.Amount);
		});
		Refresh();
	}

	private void SaveTerms() {
		TradeOffer give = new(), want = new();
		give.ReplaceWith(humanOffer);
		want.ReplaceWith(opponentOffer);
		savedTerms = (give, want);
	}

	private void AddReview() {
		if (!humanOffer.IsEmpty() || !opponentOffer.IsEmpty() || humanOffer.HasAgreements()
				|| humanOffer.partOfPeaceTreaty) SaveTerms();
		var review = Key(this, Tr("Compare offers"), Review);
		review.Position = new Vector2(764, 142);
		review.Size = new Vector2(240, 56);
	}

	internal static void Terms(Control parent, string heading, TradeOffer offer) {
		var lines = LeaderLines.Items(offer);
		if (offer.partOfPeaceTreaty) lines.Insert(0, Localization.Tr("Peace Treaty"));
		if (offer.rightOfPassage) lines.Add(Localization.Tr("Right of Passage"));
		if (offer.mutualProtection) lines.Add(Localization.Tr("Mutual Protection Pact"));
		if (offer.allianceAgainst != null) lines.Add(TrFormat("Military Alliance against {0}", TrName(offer.allianceAgainst.civilization.name)));
		if (offer.embargoAgainst != null) lines.Add(TrFormat("Trade Embargo against {0}", TrName(offer.embargoAgainst.civilization.name)));
		if (offer.goldPerTurn is int gold) {
			int turns = Trade.DealDuration(EngineStorage.gameData);
			lines.Add(TrFormat("{0} turns · {1} gold in total", turns, (long)turns * gold + (offer.gold ?? 0)));
		}
		var header = Caption(parent, heading);
		header.AddThemeColorOverride("font_color", new Color("07585b"));
		var label = Caption(parent, lines.Count == 0 ? "—" : string.Join("\n", lines), 17);
		label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
	}

	private void Review() {
		if (panel != null) return;
		var body = Sheet(824, 576);
		long treasury = EngineStorage.gameData.players.Find(p => p.id == humanPlayerId).gold;
		var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		columns.AddThemeConstantOverride("separation", 24);
		body.AddChild(columns);
		void Column(string name, TradeOffer give, TradeOffer want) {
			var box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
			columns.AddChild(box);
			Caption(box, name, 23);
			long after = treasury + (want.gold ?? 0) - (give.gold ?? 0);
			long rate = (long)(want.goldPerTurn ?? 0) - (give.goldPerTurn ?? 0);
			var net = Caption(box, TrFormat("Treasury {0} → {1}", treasury, after), 16);
			if (rate != 0) {
				int turns = Trade.DealDuration(EngineStorage.gameData);
				net.Text += "\n" + TrFormat("Gold each turn {0} × {1}", rate.ToString("+0;-0"), turns);
			}
			net.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			net.CustomMinimumSize = new(0, 46);
			var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
				SizeFlagsVertical = SizeFlags.ExpandFill };
			box.AddChild(scroll);
			var items = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
			items.AddThemeConstantOverride("separation", 12);
			scroll.AddChild(items);
			Terms(items, Tr("We Want"), want);
			Terms(items, Tr("We Offer"), give);
		}
		if (savedTerms is { } saved) {
			Column(Tr("Saved terms"), saved.human, saved.opponent);
			columns.AddChild(new VSeparator());
		}
		Column(Tr("Current terms"), humanOffer, opponentOffer);
		var footer = new HBoxContainer();
		body.AddChild(footer);
		Key(footer, Tr("Back"), () => ClosePanel());
		Key(footer, Tr("Save terms"), () => { SaveTerms(); ClosePanel(); });
		if (savedTerms is { } previous) Key(footer, Tr("Restore terms"), () => {
			humanOffer.ReplaceWith(previous.human);
			opponentOffer.ReplaceWith(previous.opponent);
			draft = null;
			syncUis();
			UpdateText();
			ClosePanel();
		});
	}
}
