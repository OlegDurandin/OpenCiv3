using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;

// Every agreement and deal over turns in force between us and the civs we
// know, opened from the Foreign Advisor: Civ3 shows them one leader at a
// time, this puts them in one list, with what we get and pay each turn.
public partial class DealsPanel : Panel {
	private const int Width = 520;
	private const int Height = 430;

	private Label _text = new();

	public DealsPanel() {
		MouseFilter = MouseFilterEnum.Stop;
		Size = new Vector2(Width, Height);
		AddThemeStyleboxOverride("panel", new StyleBoxFlat {
			BgColor = new Color(0.93f, 0.88f, 0.74f),
			BorderColor = Color.Color8(60, 45, 30),
			BorderWidthBottom = 3,
			BorderWidthLeft = 3,
			BorderWidthRight = 3,
			BorderWidthTop = 3,
		});

		Theme theme = new();
		theme.DefaultFont = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf", null, ResourceLoader.CacheMode.Ignore);
		theme.SetFontSize("font_size", "Label", 14);
		theme.SetColor("font_color", "Label", Colors.Black);
		EspionagePanel.StyleButtons(theme, "Button");
		Theme = theme;

		Label title = new();
		title.Text = Localization.Tr("All deals");
		title.Position = new Vector2(20, 12);
		title.Size = new Vector2(Width - 40, 24);
		title.HorizontalAlignment = HorizontalAlignment.Center;
		title.AddThemeFontSizeOverride("font_size", 18);
		AddChild(title);

		ScrollContainer scroll = new();
		scroll.Position = new Vector2(20, 48);
		scroll.Size = new Vector2(Width - 40, Height - (TouchUI.Enabled ? 122 : 104));
		scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
		AddChild(scroll);

		_text.CustomMinimumSize = new Vector2(Width - 60, 0);
		_text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		if (TouchUI.Enabled) {
			_text.AddThemeFontSizeOverride("font_size", 16);
			_text.MouseFilter = MouseFilterEnum.Pass;
		}
		scroll.AddChild(_text);

		Button close = new();
		close.Text = Localization.Tr("Close");
		close.Position = new Vector2(Width - 130, Height - 44);
		close.Size = new Vector2(110, 30);
		if (TouchUI.Enabled) {
			close.Position = new(Width - 154, Height - 62);
			close.Size = new(134, 48);
		}
		close.FocusMode = FocusModeEnum.None;
		close.Pressed += Hide;
		AddChild(close);
	}

	// How far our word is trusted (see Reputation).
	public static string ReputationLine(GameData gameData, Player viewer) {
		if (Reputation.TrustedWithCredit(viewer)) {
			return Localization.Tr("Our word is good: others trust us to pay over time.");
		}
		return TrPlural("We have broken our word {0} time: others will no longer extend us credit. The next mark fades on turn {1}.",
			"We have broken our word {0} times: others will no longer extend us credit. The next mark fades on turn {1}.",
			viewer.dealsBroken, gameData.turn + Reputation.TurnsUntilAMarkFades(viewer, gameData.turn));
	}

	public void Open(GameData gameData) {
		Player viewer = gameData.GetFirstHumanPlayer();
		List<string> lines = new();
		int income = 0, payments = 0;
		foreach (Player civ in ForeignRelations.KnownCivs(viewer, gameData)) {
			List<string> deals = ForeignAdvisor.DealLines(gameData, viewer, civ).ToList();
			if (deals.Count == 0) {
				continue;
			}
			lines.Add(TrName(civ.civilization.name) + ":");
			lines.AddRange(deals.Select(d => "    " + d));
			foreach ((MultiTurnDeal deal, bool weGive) in ForeignRelations.DealsBetween(viewer, civ)) {
				if (deal.dealSubType == DealSubType.GoldPerTurn) {
					if (weGive) {
						payments += deal.goldPerTurn;
					} else {
						income += deal.goldPerTurn;
					}
				}
			}
		}
		if (lines.Count == 0) {
			lines.Add(Localization.Tr("We have no deals in force."));
		} else if (income > 0 || payments > 0) {
			lines.Add("");
			lines.Add(TrFormat("Each turn we get {0} gold and pay {1}.", income, payments));
		}
		lines.Add("");
		lines.Add(ReputationLine(gameData, viewer));
		_text.Text = string.Join("\n", lines);
		if (TouchUI.Enabled) _text.GetParent<ScrollContainer>().ScrollVertical = 0;
		Show();
	}
}
