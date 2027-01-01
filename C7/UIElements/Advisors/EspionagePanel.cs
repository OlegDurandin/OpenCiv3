using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static Localization;
using Agent = C7GameData.Espionage.Agent;
using Mission = C7GameData.Espionage.Mission;
using Risk = C7GameData.Espionage.Risk;

// Civ3's Espionage screen, opened from the Foreign Advisor for the selected
// civ: pick a mission, its target city or technology, who carries it out and
// the risk to take, see what it costs and how likely it is to work, and
// launch it.
public partial class EspionagePanel : Panel {
	private ID _target;
	private readonly List<Mission> _missions = new();
	// What the mission is aimed at: cities, or technologies to steal.
	private readonly List<City> _cities = new();
	private readonly List<Tech> _techs = new();
	private readonly List<Agent> _agents = new();

	private Label _title = new();
	private OptionButton _mission;
	private OptionButton _aim;
	private OptionButton _agent;
	private OptionButton _risk;
	private Label _aimLabel = new();
	private Label _agentLabel = new();
	private Label _riskLabel = new();
	private Label _info = new();
	private Label _result = new();
	private Button _execute = new();

	// Called after a mission, so the advisor can show what changed.
	public Action MissionRun;

	private const int Width = 520;
	private const int Height = 470;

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

		_aimLabel.Position = new Vector2(20, 92);
		AddChild(_aimLabel);
		_aim = MakeOptionButton(new Vector2(130, 88));
		_aim.ItemSelected += _ => Refresh();

		_agentLabel.Text = Localization.Tr("Agent:");
		_agentLabel.Position = new Vector2(20, 132);
		AddChild(_agentLabel);
		_agent = MakeOptionButton(new Vector2(130, 128));
		_agent.ItemSelected += _ => Refresh();

		_riskLabel.Text = Localization.Tr("Risk:");
		_riskLabel.Position = new Vector2(20, 172);
		AddChild(_riskLabel);
		_risk = MakeOptionButton(new Vector2(130, 168));
		_risk.AddItem(Localization.Tr("Immediate"));
		_risk.AddItem(Localization.Tr("Carefully"));
		_risk.AddItem(Localization.Tr("Safely"));
		_risk.ItemSelected += _ => Refresh();

		_info.Position = new Vector2(20, 212);
		_info.Size = new Vector2(Width - 40, 100);
		_info.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		AddChild(_info);

		_result.Position = new Vector2(20, 316);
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

	private City SelectedCity => _cities.ElementAtOrDefault(_aim.Selected);

	private Tech SelectedTech => _techs.ElementAtOrDefault(_aim.Selected);

	private Agent? SelectedAgent => _agent.Selected >= 0 && _agent.Selected < _agents.Count ? _agents[_agent.Selected] : null;

	private Risk SelectedRisk => (Risk)Math.Max(_risk.Selected, 0);

	private void OnMissionChanged() {
		Mission mission = SelectedMission;
		_cities.Clear();
		_techs.Clear();
		_agents.Clear();
		_aim.Clear();
		_agent.Clear();
		EngineStorage.ReadGameData((GameData gameData) => {
			Player viewer = gameData.GetFirstHumanPlayer();
			Player civ = gameData.GetPlayer(_target);
			_agents.AddRange(Espionage.Agents(gameData, viewer, civ, mission));
			if (mission == Mission.StealTech) {
				_techs.AddRange(Espionage.StealableTechs(gameData, viewer, civ));
			} else {
				_cities.AddRange(Espionage.TargetCities(viewer, civ, mission));
			}
		});
		foreach (string name in mission == Mission.StealTech ? _techs.Select(t => TrName(t.Name)) : _cities.Select(c => TrName(c.name))) {
			_aim.AddItem(name);
		}
		foreach (Agent agent in _agents) {
			_agent.AddItem(AgentName(agent));
		}
		// Nothing to choose among: the reason is given below.
		_agent.Visible = _agentLabel.Visible = _agents.Count > 0;
		_aimLabel.Text = mission == Mission.StealTech ? Localization.Tr("Technology:") : Localization.Tr("City:");
		_aim.Visible = _aimLabel.Visible = _aim.ItemCount > 0 && (mission == Mission.StealTech || Espionage.NeedsCity(mission));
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
			bool available = SelectedAgent != null;
			bool affordable = false;
			if (!available) {
				lines.Add(WhyUnavailable(gameData, viewer, civ, SelectedMission));
			} else if (Espionage.NeedsCity(SelectedMission) && SelectedCity == null) {
				available = false;
				lines.Add(Localization.Tr("We do not know where their cities are."));
			} else {
				int? cost = Espionage.Cost(gameData, viewer, civ, SelectedMission, SelectedCity, SelectedRisk);
				affordable = cost.HasValue && viewer.gold >= cost.Value;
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
		Agent agent = SelectedAgent.Value;
		if (m == Mission.Propaganda) {
			City city = SelectedCity;
			if (city != null && city.residents.Count > 0) {
				int best = city.residents.Max(r => Espionage.PropagandaChance(gameData, viewer, city, r, agent));
				int worst = city.residents.Min(r => Espionage.PropagandaChance(gameData, viewer, city, r, agent));
				yield return best == worst
					? TrFormat("Each citizen is swayed with a chance of {0}%; the city joins us if 3 in 4 are.", best)
					: TrFormat("Each citizen is swayed with a chance of {0}% to {1}%; the city joins us if 3 in 4 are.", worst, best);
			}
			yield break;
		}
		int success = Espionage.SuccessChance(viewer, m, SelectedRisk, agent);
		if (m != Mission.InvestigateCity || success < 100) {
			yield return TrFormat("Chance of success: {0}%", success);
		}
		if (m == Mission.PlantSpy) {
			yield return Localization.Tr("If it fails, our agents are caught.");
		} else if (m != Mission.InvestigateCity) {
			yield return TrFormat("Chance of getting away: {0}%", Espionage.GetawayChance(viewer, m, SelectedRisk, agent));
		}
	}

	private static string AgentName(Agent agent) =>
		agent == Agent.Spy ? Localization.Tr("our spy") : Localization.Tr("our embassy");

	private static string WhyUnavailable(GameData gameData, Player viewer, Player civ, Mission m) {
		if (Espionage.InAnarchy(viewer)) {
			return Localization.Tr("We can run no missions during anarchy.");
		}
		if (Espionage.IsImmune(civ, m)) {
			return Localization.Tr("Their government is immune to this mission.");
		}
		if (m is Mission.InvestigateCity or Mission.StealTech) {
			if (m == Mission.StealTech && Espionage.IsAvailable(gameData, viewer, civ, Mission.InvestigateCity)) {
				return Localization.Tr("They know no tech we could learn now.");
			}
			return Localization.Tr("We need an embassy with them, and peace, or a planted spy and the Intelligence Agency.");
		}
		if (!Espionage.HasIntelligenceAgency(viewer)) {
			return Localization.Tr("We need the Intelligence Agency for spy missions.");
		}
		if (m == Mission.PlantSpy) {
			return Espionage.HasSpy(viewer, civ)
				? Localization.Tr("Our spy is already in place.")
				: Localization.Tr("They have no capital to plant a spy in.");
		}
		return Localization.Tr("We need a spy planted with them first.");
	}

	private void Execute() {
		Espionage.Result result = null;
		string text = "";
		EngineStorage.ReadGameData((GameData gameData) => {
			Player viewer = gameData.GetFirstHumanPlayer();
			Player civ = gameData.GetPlayer(_target);
			result = Espionage.Execute(gameData, viewer, civ, SelectedMission, SelectedCity, SelectedRisk, agent: SelectedAgent, tech: SelectedTech);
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
