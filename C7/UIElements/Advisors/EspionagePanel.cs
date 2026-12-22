using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;
using Mission = C7GameData.Espionage.Mission;
using Risk = C7GameData.Espionage.Risk;

// Civ3's Espionage screen, opened from the Foreign Advisor for the selected
// civ: pick a mission, its target city and the risk to take, see what it
// costs and how likely it is to work, and launch it.
public partial class EspionagePanel : Panel {
	private ID _target;
	private readonly List<Mission> _missions = new();
	private readonly List<City> _cities = new();

	private Label _title = new();
	private OptionButton _mission;
	private OptionButton _city;
	private OptionButton _risk;
	private Label _cityLabel = new();
	private Label _riskLabel = new();
	private Label _info = new();
	private Label _result = new();
	private Button _execute = new();

	// Called after a mission, so the advisor can show what changed.
	public Action MissionRun;

	private const int Width = 520;
	private const int Height = 430;

	public EspionagePanel() {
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
		foreach (string type in new[] { "Button", "OptionButton" }) {
			StyleButtons(theme, type);
		}
		Theme = theme;

		_title.Position = new Vector2(20, 12);
		_title.Size = new Vector2(Width - 40, 24);
		_title.HorizontalAlignment = HorizontalAlignment.Center;
		_title.AddThemeFontSizeOverride("font_size", 18);
		AddChild(_title);

		AddChild(MakeLabel(Localization.Tr("Mission:"), new Vector2(20, 52)));
		_mission = MakeOptionButton(new Vector2(130, 48));
		_mission.ItemSelected += _ => OnMissionChanged();

		_cityLabel.Text = Localization.Tr("City:");
		_cityLabel.Position = new Vector2(20, 92);
		AddChild(_cityLabel);
		_city = MakeOptionButton(new Vector2(130, 88));
		_city.ItemSelected += _ => Refresh();

		_riskLabel.Text = Localization.Tr("Risk:");
		_riskLabel.Position = new Vector2(20, 132);
		AddChild(_riskLabel);
		_risk = MakeOptionButton(new Vector2(130, 128));
		_risk.AddItem(Localization.Tr("Immediate"));
		_risk.AddItem(Localization.Tr("Carefully"));
		_risk.AddItem(Localization.Tr("Safely"));
		_risk.ItemSelected += _ => Refresh();

		_info.Position = new Vector2(20, 172);
		_info.Size = new Vector2(Width - 40, 100);
		_info.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		AddChild(_info);

		_result.Position = new Vector2(20, 276);
		_result.Size = new Vector2(Width - 40, 100);
		_result.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_result.ClipText = true;
		_result.AddThemeColorOverride("font_color", Color.Color8(110, 20, 20));
		AddChild(_result);

		_execute.Text = Localization.Tr("Execute");
		_execute.Position = new Vector2(Width - 250, Height - 44);
		_execute.Size = new Vector2(110, 30);
		_execute.FocusMode = FocusModeEnum.None;
		_execute.Pressed += Execute;
		AddChild(_execute);

		Button close = new();
		close.Text = Localization.Tr("Close");
		close.Position = new Vector2(Width - 130, Height - 44);
		close.Size = new Vector2(110, 30);
		close.FocusMode = FocusModeEnum.None;
		close.Pressed += Hide;
		AddChild(close);
	}

	// Framed buttons on the parchment, darker when hovered or pressed.
	public static void StyleButtons(Theme theme, string type) {
		StyleBoxFlat Box(Color background) => new() {
			BgColor = background,
			BorderColor = Color.Color8(60, 45, 30),
			BorderWidthBottom = 2,
			BorderWidthLeft = 2,
			BorderWidthRight = 2,
			BorderWidthTop = 2,
			ContentMarginLeft = 6,
			ContentMarginRight = 6,
		};
		theme.SetStylebox("normal", type, Box(new Color(0.85f, 0.78f, 0.6f)));
		theme.SetStylebox("hover", type, Box(new Color(0.8f, 0.72f, 0.52f)));
		theme.SetStylebox("pressed", type, Box(new Color(0.72f, 0.64f, 0.45f)));
		theme.SetStylebox("disabled", type, Box(new Color(0.88f, 0.84f, 0.74f)));
		theme.SetColor("font_color", type, Colors.Black);
		theme.SetColor("font_hover_color", type, Colors.Black);
		theme.SetColor("font_pressed_color", type, Colors.Black);
		theme.SetColor("font_disabled_color", type, Color.Color8(130, 120, 100));
	}

	private static Label MakeLabel(string text, Vector2 position) {
		return new Label { Text = text, Position = position };
	}

	private OptionButton MakeOptionButton(Vector2 position) {
		OptionButton button = new();
		button.Position = position;
		button.Size = new Vector2(Width - 150, 30);
		button.FocusMode = FocusModeEnum.None;
		AddChild(button);
		return button;
	}

	public static string MissionName(Mission m) => Localization.Tr(m switch {
		Mission.InvestigateCity => "Investigate City",
		Mission.StealTech => "Steal Technology",
		Mission.StealWorldMap => "Steal World Map",
		Mission.PlantSpy => "Plant Spy",
		Mission.StealPlans => "Steal Plans",
		Mission.Propaganda => "Initiate Propaganda",
		Mission.Sabotage => "Sabotage Production",
		_ => "Expose Enemy Spy",
	});

	public void Open(ID target) {
		_target = target;
		_result.Text = "";
		EngineStorage.ReadGameData((GameData gameData) => {
			Player viewer = gameData.GetFirstHumanPlayer();
			Player civ = gameData.GetPlayer(target);
			_title.Text = TrFormat("Espionage: {0}", TrName(civ.civilization.name));

			_missions.Clear();
			_mission.Clear();
			foreach (Mission m in Espionage.Missions) {
				_missions.Add(m);
				_mission.AddItem(MissionName(m));
			}
			int first = _missions.FindIndex(m => Espionage.IsAvailable(gameData, viewer, civ, m));
			_mission.Select(Math.Max(first, 0));
		});
		OnMissionChanged();
		Show();
	}

	private Mission SelectedMission => _missions[Math.Max(_mission.Selected, 0)];

	private City SelectedCity => _city.Selected >= 0 && _city.Selected < _cities.Count ? _cities[_city.Selected] : null;

	private Risk SelectedRisk => (Risk)Math.Max(_risk.Selected, 0);

	private void OnMissionChanged() {
		EngineStorage.ReadGameData((GameData gameData) => {
			Player civ = gameData.GetPlayer(_target);
			_cities.Clear();
			_city.Clear();
			foreach (City c in Espionage.TargetCities(civ, SelectedMission)) {
				_cities.Add(c);
				_city.AddItem(TrName(c.name));
			}
			if (_cities.Count > 0) {
				_city.Select(0);
			}
		});
		bool needsCity = Espionage.NeedsCity(SelectedMission);
		_city.Visible = _cityLabel.Visible = needsCity;
		bool hasRisk = Espionage.HasRisk(SelectedMission);
		_risk.Visible = _riskLabel.Visible = hasRisk;
		if (!hasRisk) {
			_risk.Select(0);
		}
		Refresh();
	}

	private void Refresh() {
		EngineStorage.ReadGameData((GameData gameData) => {
			Player viewer = gameData.GetFirstHumanPlayer();
			Player civ = gameData.GetPlayer(_target);
			List<string> lines = new();
			bool available = Espionage.IsAvailable(gameData, viewer, civ, SelectedMission);
			bool affordable = false;
			if (!available) {
				lines.Add(WhyUnavailable(gameData, viewer, civ, SelectedMission));
			} else {
				int? cost = Espionage.Cost(gameData, viewer, civ, SelectedMission, SelectedCity, SelectedRisk);
				affordable = cost.HasValue && viewer.gold >= cost.Value;
				lines.Add(TrFormat("Agent: {0}", AgentName(Espionage.AgentOf(viewer, civ))));
				if (cost.HasValue) {
					lines.Add(TrFormat("Cost: {0} gold (we have {1})", cost.Value, viewer.gold));
				}
				lines.AddRange(ChanceLines(gameData, viewer, civ));
				if (!affordable) {
					lines.Add(Localization.Tr("We cannot afford it."));
				}
			}
			_info.Text = string.Join("\n", lines);
			_execute.Disabled = !available || !affordable;
		});
	}

	private IEnumerable<string> ChanceLines(GameData gameData, Player viewer, Player civ) {
		Mission m = SelectedMission;
		if (m == Mission.Propaganda) {
			City city = SelectedCity;
			if (city != null && city.residents.Count > 0) {
				int best = city.residents.Max(r => Espionage.PropagandaChance(gameData, viewer, city, r));
				int worst = city.residents.Min(r => Espionage.PropagandaChance(gameData, viewer, city, r));
				yield return best == worst
					? TrFormat("Each citizen is swayed with a chance of {0}%; the city joins us if 3 in 4 are.", best)
					: TrFormat("Each citizen is swayed with a chance of {0}% to {1}%; the city joins us if 3 in 4 are.", worst, best);
			}
			yield break;
		}
		if (m == Mission.InvestigateCity) {
			yield break;
		}
		yield return TrFormat("Chance of success: {0}%", Espionage.SuccessChance(viewer, civ, m, SelectedRisk));
		if (m == Mission.PlantSpy) {
			yield return Localization.Tr("If it fails, our agents are caught.");
		} else {
			yield return TrFormat("Chance of getting away: {0}%", Espionage.GetawayChance(viewer, civ, m, SelectedRisk));
		}
	}

	private static string AgentName(Espionage.Agent agent) => Localization.Tr(agent switch {
		Espionage.Agent.Embassy => "our embassy",
		Espionage.Agent.Spy => "our spy",
		_ => "our veteran spy",
	});

	private static string WhyUnavailable(GameData gameData, Player viewer, Player civ, Mission m) {
		bool spy = Espionage.HasSpy(viewer, civ);
		if (Espionage.IsDiplomatic(m)) {
			if (!spy && !(Treaties.HasEmbassy(viewer, civ) && PlayerRelationship.AtPeace(viewer, civ))) {
				return Localization.Tr("We need an embassy with them, and peace, or a spy planted with them.");
			}
			return Localization.Tr("They know no tech we could learn now.");
		}
		if (!Espionage.HasIntelligenceAgency(viewer)) {
			return Localization.Tr("We need the Intelligence Agency for spy missions.");
		}
		if (m == Mission.PlantSpy) {
			return spy
				? Localization.Tr("Our spy is already in place.")
				: Localization.Tr("We need an embassy with them, and peace, to plant a spy.");
		}
		if (!spy) {
			return Localization.Tr("We need a spy planted with them first.");
		}
		return Localization.Tr("Their government is immune to propaganda.");
	}

	private void Execute() {
		Espionage.Result result = null;
		string text = "";
		EngineStorage.ReadGameData((GameData gameData) => {
			Player viewer = gameData.GetFirstHumanPlayer();
			Player civ = gameData.GetPlayer(_target);
			result = Espionage.Execute(gameData, viewer, civ, SelectedMission, SelectedCity, SelectedRisk);
			if (result != null) {
				text = Describe(gameData, result);
			}
		});
		_result.Text = text;
		OnMissionChanged();
		MissionRun?.Invoke();
	}

	private static string Describe(GameData gameData, Espionage.Result r) {
		List<string> lines = new();
		if (r.succeeded) {
			lines.Add(r.mission switch {
				Mission.InvestigateCity => CityReport(r.city),
				Mission.StealTech => TrFormat("Our agents stole the secrets of {0}!", TrName(r.stolenTech.Name)),
				Mission.StealWorldMap => Localization.Tr("Our agents copied their world map."),
				Mission.PlantSpy => Localization.Tr("Our spy is in place."),
				Mission.StealPlans => Localization.Tr("We know where their troops are, for this turn."),
				Mission.Sabotage => TrFormat("Our agents destroyed {0} shields in {1}.", r.shieldsDestroyed, TrName(r.city.name)),
				Mission.Propaganda => TrFormat("{0} has revolted and joined us!", TrName(r.city.name)),
				_ => Localization.Tr("We exposed their spy!"),
			});
		} else if (r.mission == Mission.Propaganda) {
			lines.Add(TrFormat("Our propaganda swayed {0} of {1} citizens: too few to win the city over.", r.citizensSwayed, r.city.residents.Count));
			if (r.citizensSwayed > 0) {
				lines.Add(Localization.Tr("The swayed citizens are confused and unhappy for a while."));
			}
		} else if (r.noSpyFound) {
			lines.Add(Localization.Tr("We found no spy of theirs."));
		} else {
			lines.Add(Localization.Tr("The mission failed."));
		}
		if (r.caught) {
			lines.Add(Localization.Tr("Our agents were caught: an international incident!"));
		}
		if (r.war) {
			lines.Add(Localization.Tr("They have declared war on us!"));
		}
		return string.Join("\n", lines);
	}

	private static string CityReport(City city) {
		List<string> parts = new() {
			TrFormat("{0}, size {1}.", TrName(city.name), city.residents.Count),
		};
		if (city.itemBeingProduced != null) {
			parts.Add(TrFormat("Building: {0} ({1} shields stored).", TrName(city.itemBeingProduced.name), city.shieldsStored));
		}
		List<string> buildings = city.constructed_buildings.Select(b => TrName(b.building.name)).ToList();
		parts.Add(buildings.Count > 0 ? TrFormat("Improvements: {0}.", string.Join(", ", buildings)) : Localization.Tr("No improvements."));
		List<string> units = city.location.unitsOnTile
			.GroupBy(u => u.unitType.name)
			.Select(g => g.Count() > 1 ? $"{TrName(g.Key)} x{g.Count()}" : TrName(g.Key))
			.ToList();
		parts.Add(units.Count > 0 ? TrFormat("Units: {0}.", string.Join(", ", units)) : Localization.Tr("No units."));
		return string.Join(" ", parts);
	}
}
