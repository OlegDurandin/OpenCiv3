using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;
using Resource = C7GameData.Resource;

// The Foreign Advisor: the leaders of the civs we have met, with how each
// feels about us and who is at war (red lines) or allied (green lines) with
// whom. Clicking a leader shows, in the tabs on the right, the treaties and
// deals we have with that civ, what it could trade, and, if we have an
// embassy or a spy in its capital, its details; clicking the chosen leader
// again opens talks with it, as a click on a leader does in Civ3. The
// Espionage button opens the missions against it (see EspionagePanel).
[GlobalClass]
[Tool]
public partial class ForeignAdvisor : Control {

	[Export] public TextureRect background;

	private TextureRect treaties;
	private TextureButton treatiesButton;
	private TextureRect trades;
	private TextureButton tradesButton;
	private TextureRect details;
	private TextureButton detailsButton;

	private TextureButton _close;
	private TextureRect _advisorHead;
	private TextureButton _dialogBox;
	private Label _dialogBoxLabel;

	// The leaders and the lines between them, rebuilt each time the advisor
	// is shown.
	private Control _civsLayer = new();
	private Label _tabText = new();
	private Theme _textTheme = new();
	private Theme _smallTextTheme = new();
	private Button _espionageButton = new();
	private EspionagePanel _espionage = new();
	private Button _dealsButton = new();
	private DealsPanel _deals = new();

	private enum Tab { Treaties, Trades, Details }
	private Tab _tab = Tab.Treaties;
	private ID _selected;
	private OptionButton contacts;
	private ScrollContainer report;
	private Button talk;
	private readonly List<ID> contactIds = new();

	// The area the leaders are laid out in.
	private static readonly Rect2 LeadersArea = new(80, 70, 645, 630);
	private const int HeadSize = 115;
	private const int MaxPerRing = 12;

	public ForeignAdvisor() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		background.Texture = TextureLoader.Load("advisors.foreign.background");

		FontFile font = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf", null, ResourceLoader.CacheMode.Ignore);
		_textTheme.DefaultFont = font;
		_textTheme.SetFontSize("font_size", "Label", 13);
		_textTheme.SetColor("font_color", "Label", Colors.Black);
		_smallTextTheme.DefaultFont = font;
		_smallTextTheme.SetFontSize("font_size", "Label", 12);
		_smallTextTheme.SetColor("font_color", "Label", Colors.Black);

		_advisorHead = AdvisorUtils.CreateAdvisorHead(background, AdvisorHead.Advisor.Foreign);
		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<Advisors>().Hide(); };
		(_dialogBox, _dialogBoxLabel) = AdvisorUtils.CreateAdvisorDialogBox(background);

		background.AddChild(_civsLayer);

		// Tabs
		Vector2 tabsPosition = new(740, 300);
		if (TouchUI.Enabled) {
			CreateTouchReport();
		} else {
			CreateTabs(tabsPosition);
			CreateTabHeaders(tabsPosition);

			_tabText.Theme = _smallTextTheme;
			_tabText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			_tabText.Position = tabsPosition + new Vector2(10, 26);
			_tabText.Size = new Vector2(205, 205);
			_tabText.ClipText = true;
			background.AddChild(_tabText);
		}

		AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), Localization.Tr("FOREIGN ADVISOR"));

		// Civ3's Espionage screen, for the selected civ.
		_espionageButton.Text = Localization.Tr("Espionage");
		_espionageButton.Position = tabsPosition + new Vector2(10, 240);
		_espionageButton.Size = new Vector2(205, 30);
		_espionageButton.FocusMode = FocusModeEnum.None;
		Theme buttonTheme = new();
		EspionagePanel.StyleButtons(buttonTheme, "Button");
		_espionageButton.Theme = buttonTheme;
		_espionageButton.Pressed += () => {
			if (_selected != null) {
				_deals.Hide();
				_espionage.Open(_selected);
			}
		};
		background.AddChild(_espionageButton);

		_espionage.Position = new Vector2(TouchUI.Enabled ? 110 : 250, 170);
		_espionage.Hide();
		_espionage.MissionRun = () => EngineStorage.ReadGameData((GameData gd) => {
			Player human = gd.GetFirstHumanPlayer();
			BuildLeaders(gd, human, ForeignRelations.KnownCivs(human, gd));
			RefreshTab(gd);
		});
		background.AddChild(_espionage);

		// Every deal in force, with everyone.
		_dealsButton.Text = Localization.Tr("All deals");
		_dealsButton.Position = tabsPosition + new Vector2(10, 276);
		_dealsButton.Size = new Vector2(205, 30);
		_dealsButton.FocusMode = FocusModeEnum.None;
		_dealsButton.Theme = buttonTheme;
		_dealsButton.Pressed += () => {
			_espionage.Hide();
			EngineStorage.ReadGameData(_deals.Open);
		};
		background.AddChild(_dealsButton);

		if (TouchUI.Enabled) {
			_espionageButton.Position = new(732, 656);
			_espionageButton.Size = new(136, 48);
			_dealsButton.Position = new(874, 656);
			_dealsButton.Size = new(136, 48);
		}
		_deals.Position = TouchUI.Enabled ? new Vector2(110, 142) : new Vector2(250, 170);
		_deals.Hide();
		background.AddChild(_deals);
	}

	private void CreateTouchReport() {
		var theme = new Theme();
		EspionagePanel.StyleButtons(theme, "OptionButton");
		EspionagePanel.StyleButtons(theme, "Button");
		contacts = new OptionButton {
			Theme = theme, Position = new(732, 238), Size = new(278, 48), FitToLongestItem = false,
			ClipText = true, FocusMode = FocusModeEnum.None
		};
		contacts.GetPopup().AddThemeConstantOverride("v_separation", 26);
		contacts.ItemSelected += index => {
			if (index >= 0 && index < contactIds.Count) SelectLeader(contactIds[(int)index]);
		};
		background.AddChild(contacts);

		var group = new ButtonGroup();
		var tabs = new[] { (Tab.Treaties, "Treaties"), (Tab.Trades, "Trade"), (Tab.Details, "Details") };
		foreach (var (tab, name) in tabs) {
			var button = new Button {
				Text = Localization.Tr(name), Theme = theme, Position = new(732 + 94 * (int)tab, 292),
				Size = new(90, 46), ButtonGroup = group, ToggleMode = true, FocusMode = FocusModeEnum.None
			};
			button.SetPressedNoSignal(tab == _tab);
			button.AddThemeFontSizeOverride("font_size", 14);
			button.AddThemeStyleboxOverride("pressed", new StyleBoxFlat { BgColor = new("155635") });
			button.AddThemeColorOverride("font_pressed_color", Colors.White);
			button.Pressed += () => SelectTab(tab);
			background.AddChild(button);
		}
		report = new ScrollContainer {
			Position = new(732, 342), Size = new(278, 254), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		var paper = new StyleBoxFlat { BgColor = new("fff1d2") };
		paper.SetContentMarginAll(8);
		report.AddThemeStyleboxOverride("panel", paper);
		_tabText.Theme = _textTheme;
		_tabText.AddThemeFontSizeOverride("font_size", 16);
		_tabText.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_tabText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_tabText.MouseFilter = MouseFilterEnum.Pass;
		report.AddChild(_tabText);
		background.AddChild(report);
		talk = new Button {
			Theme = theme, Text = Localization.Tr("Open negotiations"), FocusMode = FocusModeEnum.None,
			Position = new(732, 602), Size = new(278, 48)
		};
		talk.Pressed += () => {
			if (_selected != null) TalkTo(_selected);
		};
		background.AddChild(talk);
	}

	private void SelectLeader(ID id) {
		_selected = id;
		if (TouchUI.Enabled) {
			_espionage.Hide();
			_deals.Hide();
		}
		EngineStorage.ReadGameData(gd => {
			var human = gd.GetFirstHumanPlayer();
			BuildLeaders(gd, human, ForeignRelations.KnownCivs(human, gd));
			RefreshTab(gd);
		});
	}

	private void CreateTabs(Vector2 tabsPosition) {
		treaties = new TextureRect { Texture = TextureLoader.Load("advisors.foreign.navigation.treaties") };
		treatiesButton = new Civ3TextureButton();
		treaties.SetPosition(tabsPosition);
		background.AddChild(treaties);

		trades = new TextureRect { Texture = TextureLoader.Load("advisors.foreign.navigation.trades") };
		tradesButton = new Civ3TextureButton();
		trades.SetPosition(tabsPosition);
		background.AddChild(trades);

		details = new TextureRect { Texture = TextureLoader.Load("advisors.foreign.navigation.details") };
		detailsButton = new Civ3TextureButton();
		details.SetPosition(tabsPosition);
		background.AddChild(details);

		treaties.Show();
		trades.Hide();
		details.Hide();
	}

	private void CreateTabHeaders(Vector2 tabsPosition) {
		Vector2 buttonSize = new(74, 18);
		Vector2 xShift = new(buttonSize.X + 3, 0);

		(TextureButton button, Tab tab, string name)[] headers = {
			(treatiesButton, Tab.Treaties, "Treaties"),
			(tradesButton, Tab.Trades, "Trade"),
			(detailsButton, Tab.Details, "Details"),
		};
		for (int i = 0; i < headers.Length; i++) {
			(TextureButton button, Tab tab, string name) = headers[i];
			button.SetSize(buttonSize);
			button.Pressed += () => SelectTab(tab);
			button.SetPosition(tabsPosition + xShift * i);
			background.AddChild(button);

			Label title = new();
			title.Theme = _smallTextTheme;
			title.Text = Localization.Tr(name);
			title.HorizontalAlignment = HorizontalAlignment.Center;
			title.Size = buttonSize;
			title.Position = tabsPosition + xShift * i + new Vector2(0, 1);
			title.MouseFilter = MouseFilterEnum.Ignore;
			background.AddChild(title);
		}
	}

	private void SelectTab(Tab tab) {
		_tab = tab;
		if (report == null) {
			treaties.Visible = tab == Tab.Treaties;
			trades.Visible = tab == Tab.Trades;
			details.Visible = tab == Tab.Details;
		}
		EngineStorage.ReadGameData(RefreshTab);
	}

	public void ShowAdvisor() {
		Show();

		EngineStorage.ReadGameData((GameData gameData) => {
			Player player = gameData.GetFirstHumanPlayer();
			List<Player> known = ForeignRelations.KnownCivs(player, gameData);
			if (_selected == null || !known.Any(p => p.id == _selected)) {
				_selected = known.FirstOrDefault()?.id;
			}
			BuildLeaders(gameData, player, known);
			RefreshTab(gameData);
			_espionage.Hide();
			_deals.Hide();
			_espionageButton.Visible = EspionageAvailable(gameData, player);
			_dealsButton.Visible = known.Count > 0;

			List<Player> enemies = known.Where(p => PlayerRelationship.AtWar(player, p)).ToList();
			_dialogBoxLabel.Text = known.Count == 0
				? Localization.Tr("We have met no one yet.")
				: enemies.Count == 0
					? Localization.Tr("We are at peace with everyone.")
					: TrFormat("At war with: {0}", string.Join(", ", enemies.Select(p => TrName(p.civilization.name))));

			AdvisorHead.Mood mood = enemies.Count == 0 ? AdvisorHead.Mood.Happy : AdvisorHead.Mood.Sad;
			_advisorHead.Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Foreign, mood, player.EraIndex());
		});
	}

	// The Espionage screen opens once diplomats are known (Writing) and there
	// is someone to spy on.
	public static bool EspionageAvailable(GameData gameData, Player player) {
		return ForeignRelations.KnownCivs(player, gameData).Count > 0
			&& gameData.techs.Any(t => t.EnablesDiplomats && player.knownTechs.Contains(t.id));
	}

	// Shows the Espionage screen for the chosen civ, for the E button of the
	// status box.
	public void OpenEspionage() {
		if (_espionageButton.Visible && _selected != null) {
			_deals.Hide();
			_espionage.Open(_selected);
		}
	}

	// Closes the advisor and opens talks with the civ.
	private void TalkTo(ID civ) {
		this.GetParent<Advisors>().Hide();
		Node node = this;
		while (node != null && node is not Game) {
			node = node.GetParent();
		}
		(node as Game)?.OnDiplomacySelected(new ParameterWrapper<ID>(civ));
	}

	// Lays the leaders out in a grid, with lines for the wars and alliances
	// between them.
	private void BuildLeaders(GameData gameData, Player viewer, List<Player> known) {
		foreach (Node child in _civsLayer.GetChildren()) {
			_civsLayer.RemoveChild(child);
			child.QueueFree();
		}
		if (contacts != null) {
			contactIds.Clear();
			contacts.Clear();
			foreach (var other in known.OrderBy(c => TrName(c.civilization.name))) {
				contacts.AddItem(TrName(other.civilization.name));
				contactIds.Add(other.id);
			}
			contacts.Select(contactIds.IndexOf(_selected));
			contacts.Disabled = talk.Disabled = known.Count == 0;
		}
		if (known.Count == 0) {
			return;
		}

		// The leaders sit around an ellipse, as in Civ3, so that no line
		// between two of them runs through a third; many leaders take two
		// rings.
		List<List<Player>> rings = known.Count <= MaxPerRing
			? new() { known }
			: new() { known.Take((known.Count * 3 + 4) / 5).ToList(), known.Skip((known.Count * 3 + 4) / 5).ToList() };
		Vector2 middle = LeadersArea.GetCenter();
		float labelHeight = 36;
		float outerSpacing = (float)(Math.PI * (LeadersArea.Size.X + LeadersArea.Size.Y) / 2 * 0.75) / rings[0].Count;
		float headSize = Math.Clamp(outerSpacing * 0.7f, 40, HeadSize);
		float labelWidth = Math.Clamp(outerSpacing, 110, 200);
		Vector2 radius = new(LeadersArea.Size.X / 2 - labelWidth / 2, (LeadersArea.Size.Y - headSize - labelHeight) / 2);

		Dictionary<Player, Vector2> centers = new();
		for (int r = 0; r < rings.Count; r++) {
			Vector2 ringRadius = radius * (r == 0 ? 1 : 0.5f);
			for (int i = 0; i < rings[r].Count; i++) {
				// Clockwise from the top; the inner ring is turned half a step.
				double angle = 2 * Math.PI * (i + 0.5 * r) / rings[r].Count - Math.PI / 2;
				Vector2 offset = new((float)Math.Cos(angle) * ringRadius.X, (float)Math.Sin(angle) * ringRadius.Y);
				centers[rings[r][i]] = middle + offset - new Vector2(0, labelHeight / 2);
			}
		}

		// Lines first, so the leaders are drawn over them.
		for (int i = 0; i < known.Count; i++) {
			for (int j = i + 1; j < known.Count; j++) {
				ForeignRelations.Link link = ForeignRelations.Between(known[i], known[j]);
				if (link == ForeignRelations.Link.None) {
					continue;
				}
				Line2D line = new();
				line.Width = 3;
				line.DefaultColor = link == ForeignRelations.Link.War ? new Color(0.8f, 0.1f, 0.1f, 0.7f) : new Color(0.1f, 0.6f, 0.1f, 0.7f);
				line.AddPoint(centers[known[i]]);
				line.AddPoint(centers[known[j]]);
				_civsLayer.AddChild(line);
			}
		}

		foreach (Player civ in known) {
			Vector2 center = centers[civ];
			Vector2 headTopLeft = center - new Vector2(headSize / 2, headSize / 2);

			if (civ.id == _selected) {
				ColorRect highlight = new();
				highlight.Color = new Color(1, 1, 1, 0.5f);
				highlight.Position = headTopLeft - new Vector2(4, 4);
				highlight.Size = new Vector2(headSize + 8, headSize + 8);
				highlight.MouseFilter = MouseFilterEnum.Ignore;
				_civsLayer.AddChild(highlight);
			}

			TextureButton head = new();
			head.TextureNormal = LeaderHead.Load(civ, viewer, gameData);
			head.IgnoreTextureSize = true;
			head.StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered;
			head.Position = headTopLeft;
			head.Size = new Vector2(headSize, headSize);
			head.TooltipText = civ.id == _selected
				? TrName(civ.civilization.leader) + "\n" + Localization.Tr("Click again to talk.")
				: TrName(civ.civilization.leader);
			ID id = civ.id;
			head.Pressed += () => {
				if (_selected == id) {
					TalkTo(id);
					return;
				}
				SelectLeader(id);
			};
			_civsLayer.AddChild(head);

			Label name = new();
			name.Theme = _textTheme;
			name.Text = Diplomacy.CivNameWithAttitude(civ, viewer, gameData) + "\n" + StatusWith(gameData, viewer, civ);
			name.HorizontalAlignment = HorizontalAlignment.Center;
			name.Position = new Vector2(center.X - labelWidth / 2, headTopLeft.Y + headSize + 2);
			name.Size = new Vector2(labelWidth, labelHeight);
			name.MouseFilter = MouseFilterEnum.Ignore;
			_civsLayer.AddChild(name);
		}
	}

	private static string StatusWith(GameData gameData, Player viewer, Player civ) {
		if (PlayerRelationship.AtWar(viewer, civ)) {
			return Localization.Tr("War");
		}
		List<MultiTurnDeal> agreements = Treaties.AgreementsBetween(viewer, civ);
		if (agreements.Any(d => d.dealSubType == DealSubType.MilitaryAlliance)) {
			return Localization.Tr("Ally");
		}
		if (agreements.Any(d => d.dealSubType == DealSubType.MutualProtectionPact)) {
			return Localization.Tr("Pact");
		}
		return Localization.Tr("Peace");
	}

	private void RefreshTab(GameData gameData) {
		Player viewer = gameData.GetFirstHumanPlayer();
		Player civ = _selected == null ? null : gameData.players.Find(p => p.id == _selected);
		if (civ == null) {
			_tabText.Text = "";
			return;
		}
		List<string> lines = new() { TrName(civ.civilization.name).ToUpper() };
		lines.AddRange(_tab switch {
			Tab.Treaties => TreatyLines(gameData, viewer, civ),
			Tab.Trades => TradeLines(gameData, viewer, civ),
			_ => DetailLines(gameData, viewer, civ),
		});
		_tabText.Text = string.Join("\n", lines);
		if (report != null) report.ScrollVertical = 0;
	}

	public static string ResourceName(GameData gameData, string key) {
		Resource r = gameData.Resources.Find(x => x.Key == key);
		return r != null ? TrName(r.Name) : key;
	}

	private static IEnumerable<string> TreatyLines(GameData gameData, Player viewer, Player civ) {
		if (PlayerRelationship.AtWar(viewer, civ)) {
			yield return Localization.Tr("We are at war.");
		} else if (gameData.AreInLockedPeace(viewer, civ)) {
			yield return Localization.Tr("We are at peace for good.");
		} else {
			yield return Localization.Tr("We are at peace.");
		}
		yield return Treaties.HasEmbassy(viewer, civ) ? Localization.Tr("We have an embassy with them.") : Localization.Tr("We have no embassy with them.");
		if (Treaties.HasEmbassy(civ, viewer)) {
			yield return Localization.Tr("They have an embassy with us.");
		}

		foreach (string line in DealLines(gameData, viewer, civ)) {
			yield return line;
		}
	}

	// The agreements and the deals over turns in force between the two,
	// with the turns each has left.
	public static IEnumerable<string> DealLines(GameData gameData, Player viewer, Player civ) {
		foreach (MultiTurnDeal agreement in Treaties.AgreementsBetween(viewer, civ)) {
			string label = Diplomacy.AgreementLabel(Treaties.OfferFor(agreement, gameData));
			int turns = agreement.TurnsRemaining(gameData.turn);
			yield return turns > 0
				? TrPlural("{1}: {0} turn left", "{1}: {0} turns left", turns, label)
				: TrFormat("{0}: may be cancelled", label);
		}

		foreach ((MultiTurnDeal deal, bool weGive) in ForeignRelations.DealsBetween(viewer, civ)) {
			string what = deal.dealSubType == DealSubType.GoldPerTurn
				? TrFormat("{0} gold per turn", deal.goldPerTurn)
				: ResourceName(gameData, deal.resourcePerTurn);
			string line = weGive ? TrFormat("We give: {0}", what) : TrFormat("They give: {0}", what);
			yield return TrPlural("{1} ({0} turn)", "{1} ({0} turns)", deal.TurnsRemaining(gameData.turn), line);
		}
	}

	private static IEnumerable<string> TradeLines(GameData gameData, Player viewer, Player civ) {
		if (PlayerRelationship.AtWar(viewer, civ)) {
			yield return Localization.Tr("We do not trade with our enemies.");
			yield break;
		}
		List<string> techs = gameData.techs
			.Where(t => civ.knownTechs.Contains(t.id) && !viewer.knownTechs.Contains(t.id))
			.Select(t => TrName(t.Name)).ToList();
		yield return techs.Count > 0 ? TrFormat("Their techs: {0}", string.Join(", ", techs)) : Localization.Tr("They know no tech we lack.");

		List<string> theirs = Trade.ResourcesFor(gameData, civ, viewer).Select(r => TrName(r.Name)).ToList();
		if (theirs.Count > 0) {
			yield return TrFormat("They can spare: {0}", string.Join(", ", theirs));
		}
		List<string> ours = Trade.ResourcesFor(gameData, viewer, civ).Select(r => TrName(r.Name)).ToList();
		if (ours.Count > 0) {
			yield return TrFormat("We could sell them: {0}", string.Join(", ", ours));
		}
		if (Trade.CanGiveWorldMap(civ, viewer)) {
			yield return Localization.Tr("They could trade their world map.");
		}
		List<string> contacts = Trade.ContactsFor(gameData, civ, viewer).Select(p => TrName(p.civilization.name)).ToList();
		if (contacts.Count > 0) {
			yield return TrFormat("They could introduce us to: {0}", string.Join(", ", contacts));
		}
	}

	private static IEnumerable<string> DetailLines(GameData gameData, Player viewer, Player civ) {
		yield return TrFormat("Leader: {0}", LeaderWithTitle(civ.civilization));
		int knownBreaches = Reputation.KnownBreaches(civ, viewer);
		if (knownBreaches > 0) {
			yield return TrPlural("They have broken their word {0} time.", "They have broken their word {0} times.", knownBreaches);
		}
		if (!ForeignRelations.CanSeeDetails(viewer, civ)) {
			yield return Localization.Tr("We need an embassy in their capital to learn more.");
			yield break;
		}
		yield return TrFormat("Government: {0}", TrName(civ.government.name));
		yield return TrFormat("Treasury: {0} gold", civ.gold);
		yield return TrPlural("{0} city", "{0} cities", civ.cities.Count);

		List<string> enemies = ForeignRelations.EnemiesOf(civ, viewer, gameData)
			.Select(p => p == viewer ? Localization.Tr("us") : TrName(p.civilization.name)).ToList();
		yield return enemies.Count > 0 ? TrFormat("Their wars: {0}", string.Join(", ", enemies)) : Localization.Tr("At peace with everyone we know.");

		List<string> allies = ForeignRelations.KnownCivs(viewer, gameData).Append(viewer)
			.Where(p => p != civ && ForeignRelations.Between(civ, p) == ForeignRelations.Link.Alliance)
			.Select(p => p == viewer ? Localization.Tr("us") : TrName(p.civilization.name)).ToList();
		if (allies.Count > 0) {
			yield return TrFormat("Allied with: {0}", string.Join(", ", allies));
		}
		if (Espionage.HasSpy(viewer, civ)) {
			yield return Localization.Tr("We have a spy in their capital.");
		}
	}
}
