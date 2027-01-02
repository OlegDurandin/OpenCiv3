using System.Linq;
using Godot;
using Serilog;
using C7Engine;
using C7GameData;

/**
 * Handles managing the advisor screens.
 * Showing them, hiding them... maybe some other things eventually.
 * This is part of the effort to de-centralize from Game.cs and be more event driven.
 */
public partial class Advisors : CenterContainer {
	private ILogger log = LogManager.ForContext<Advisors>();

	private string latest = C7Action.ShowDomesticAdvisor;

	[Export] public DomesticAdvisor domesticAdvisor;
	[Export] public TradeAdvisor tradeAdvisor;
	[Export] public MilitaryAdvisor militaryAdvisor;
	[Export] public ForeignAdvisor foreignAdvisor;
	[Export] public CulturalAdvisor culturalAdvisor;
	[Export] public ScienceAdvisor scienceAdvisor;

	public override void _Ready() {
		Hide();
	}

	internal bool RestoringReport { get; private set; }
	internal event System.Action<City, System.Action> CityRequested;
	internal event System.Action<UnitPrototype> UnitsRequested;
	internal event System.Action<Tile> TileRequested;

	internal void VisitCity(City city) => CityRequested?.Invoke(city, RestoreReport);
	internal void VisitUnits(UnitPrototype type) => UnitsRequested?.Invoke(type);
	internal void VisitTile(Tile tile) => TileRequested?.Invoke(tile);

	private void RestoreReport() {
		RestoringReport = true;
		try { ShowLatestAdvisor(); }
		finally { RestoringReport = false; }
	}

	internal void AddSwitcher(Control parent) {
		var tabs = new[] {
			(C7Action.ShowDomesticAdvisor, "Domestic Advisor"),
			(C7Action.ShowTradeAdvisor, "Trade Advisor"),
			(C7Action.ShowMilitaryAdvisor, "Military Advisor"),
			(C7Action.ShowForeignAdvisor, "Foreign Advisor"),
			(C7Action.ShowCulturalAdvisor, "Cultural Advisor"),
			(C7Action.ShowScienceAdvisor, "Science Advisor")
		};
		var switcher = new Godot.MenuButton {
			Name = "AdvisorSwitcher", Text = Tr("Advisors") + "  ▾", Position = new(12, 9), Size = new(144, 46),
			FocusMode = FocusModeEnum.None, Flat = false
		};
		var face = new StyleBoxFlat { BgColor = new("fff1cf"), BorderColor = new("886639") };
		face.SetBorderWidthAll(1);
		switcher.AddThemeStyleboxOverride("normal", face);
		switcher.AddThemeColorOverride("font_color", new("155635"));
		parent.AddChild(switcher);
		var menu = switcher.GetPopup();
		menu.AddThemeFontSizeOverride("font_size", 17);
		menu.AddThemeConstantOverride("v_separation", 26);
		foreach (var (_, label) in tabs) menu.AddRadioCheckItem(Tr(label));
		switcher.AboutToPopup += () => {
			for (int i = 0; i < tabs.Length; i++)
				menu.SetItemChecked(i, tabs[i].Item1 == latest);
		};
		menu.IndexPressed += index => {
			string target = tabs[index].Item1;
			if (target != latest) OnShowSpecificAdvisor(target);
		};
	}

	private void OnShowGameView(string gameView) {
		HideAdvisors();
		Hide();
	}
	private void OnShowGameView() {
		OnShowGameView(null);
	}

	private void ShowLatestAdvisor() {
		OnShowSpecificAdvisor(latest);
	}

	private void OnShowSpecificAdvisor(string advisorType) {
		if (advisorType != latest) {
			latest = advisorType;
			HideAdvisors();
		}

		switch (advisorType) {
			case C7Action.ShowDomesticAdvisor:
				domesticAdvisor.ShowAdvisor();
				break;
			case C7Action.ShowTradeAdvisor:
				tradeAdvisor.ShowAdvisor();
				break;
			case C7Action.ShowForeignAdvisor:
				foreignAdvisor.ShowAdvisor();
				break;
			case C7Action.ShowMilitaryAdvisor:
				militaryAdvisor.ShowAdvisor();
				break;
			case C7Action.ShowCulturalAdvisor:
				culturalAdvisor.ShowAdvisor();
				break;
			case C7Action.ShowScienceAdvisor:
				scienceAdvisor.ShowAdvisor();
				break;
			default:
				log.Warning("Unknown advisor type: " + advisorType);
				break;
		}

		Show();
	}

	private void HideAdvisors() {
		domesticAdvisor.Hide();
		tradeAdvisor.Hide();
		militaryAdvisor.Hide();
		foreignAdvisor.Hide();
		culturalAdvisor.Hide();
		scienceAdvisor.Hide();
	}

	public void OnHide() {
		if (scienceAdvisor.Visible) {
			if (scienceAdvisor.ClosePlan()) return;
			Player controller = null;
			EngineStorage.ReadGameData(data => {
				controller = data.players.First(p => p.id == EngineStorage.uiControllerID);
			});
			if (controller.currentlyResearchedTech == null) {
				new MsgScienceGuidance().send();
				return;
			}
		}

		OnShowGameView();
	}
}
