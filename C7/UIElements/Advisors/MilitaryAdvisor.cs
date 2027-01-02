using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using static C7GameData.MilitaryReport;
using static Localization;

// Our army beside that of a civ we have met, by city or by type of unit, with
// our leaders, the prisoners on both sides and the advisor's counsel. What we
// get to see of theirs is up to MilitaryReport. The lists of the desktop
// screen are in MilitaryAdvisor.Lists.cs.
[GlobalClass]
[Tool]
public partial class MilitaryAdvisor : Control {

	[Export] public TextureRect background;

	private TextureButton _close;
	private TextureRect _advisorHead;
	private TextureButton _dialogBox;
	private Label _dialogBoxLabel;

	private Label _totalUnitsLabel;
	private Label _allowedUnitsLabel;
	private Label _unitSupportCostLabel;

	private OptionButton _rivals;
	private readonly List<ID> _rivalIds = new();
	private ID _rival;
	private Topic? _topic;

	public MilitaryAdvisor() {
		MouseFilter = MouseFilterEnum.Stop;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		background.Texture = TextureLoader.Load("advisors.military.background");

		_advisorHead = AdvisorUtils.CreateAdvisorHead(background, AdvisorHead.Advisor.Military);
		_close = AdvisorUtils.CreateExitButton(background);
		_close.Pressed += () => { this.GetParent<Advisors>().Hide(); };
		(_dialogBox, _dialogBoxLabel) = AdvisorUtils.CreateAdvisorDialogBox(background);
		_dialogBoxLabel.Size = new(185, 110);
		_dialogBoxLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_dialogBoxLabel.AddThemeFontSizeOverride("font_size", 13);
		_dialogBoxLabel.ClipText = true;
		// As in Civ3, a click on the advice brings the next one.
		_dialogBox.Pressed += () => EngineStorage.ReadGameData(data => Counsel(data, data.GetFirstHumanPlayer()));

		AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), Tr("MILITARY ADVISOR"));
		CreateRivals();

		if (TouchUI.Enabled) return;
		_totalUnitsLabel = new Label();
		background.AddChild(_totalUnitsLabel);
		_totalUnitsLabel.SetPosition(new Vector2(0, 90));
		_allowedUnitsLabel = new Label();
		background.AddChild(_allowedUnitsLabel);
		_allowedUnitsLabel.SetPosition(new Vector2(0, 139));
		_unitSupportCostLabel = new Label();
		background.AddChild(_unitSupportCostLabel);
		_unitSupportCostLabel.SetPosition(new Vector2(0, 188));
		CreateLists();
	}

	private void CreateRivals() {
		var theme = new Theme();
		EspionagePanel.StyleButtons(theme, "OptionButton");
		_rivals = new OptionButton {
			Theme = theme, FitToLongestItem = false, ClipText = true, FocusMode = FocusModeEnum.None,
			Position = TouchUI.Enabled ? new(800, 250) : new(566, 253),
			Size = TouchUI.Enabled ? new(210, 48) : new(384, 33)
		};
		if (TouchUI.Enabled) _rivals.GetPopup().AddThemeConstantOverride("v_separation", 26);
		_rivals.ItemSelected += index => {
			_rival = _rivalIds[(int)index];
			_topic = null;
			EngineStorage.ReadGameData(data => {
				Player player = data.GetFirstHumanPlayer();
				Counsel(data, player);
				ShowForces(data, player);
			});
		};
		background.AddChild(_rivals);
	}

	public void ShowAdvisor() {
		Show();

		EngineStorage.ReadGameData((GameData gameData) => {
			Player player = gameData.GetFirstHumanPlayer();
			ListRivals(gameData, player);
			Counsel(gameData, player);
			ShowForces(gameData, player);
		});
	}

	// The civs we know; to begin with, one that we are at war with.
	private void ListRivals(GameData gameData, Player player) {
		var known = ForeignRelations.KnownCivs(player, gameData).OrderBy(p => TrName(p.civilization.name)).ToList();
		if (known.All(p => p.id != _rival)) {
			_rival = (known.FirstOrDefault(p => PlayerRelationship.AtWar(player, p)) ?? known.FirstOrDefault())?.id;
			_topic = null;
		}
		_rivals.Clear();
		_rivalIds.Clear();
		foreach (Player other in known) {
			_rivals.AddItem(TrFormat(PlayerRelationship.AtWar(player, other) ? "{0} (at war)" : "{0} (at peace)", TrName(other.civilization.name)));
			_rivalIds.Add(other.id);
		}
		_rivals.Visible = known.Count > 0;
		if (known.Count > 0) _rivals.Select(_rivalIds.IndexOf(_rival));
	}

	private Player Rival(GameData gameData) => _rival == null ? null : gameData.players.Find(p => p.id == _rival);

	private void Counsel(GameData gameData, Player player) {
		var (topic, advice) = NextAdvice(gameData, player, Rival(gameData), _topic);
		_topic = topic;
		var (mood, text) = advice.Counsel switch {
			MilitaryReport.Counsel.Weak => (AdvisorHead.Mood.Angry, Tr("Compared to them, our army is weak!")),
			MilitaryReport.Counsel.Average => (AdvisorHead.Mood.Sad, Tr("Their army is a match for ours.")),
			MilitaryReport.Counsel.Strong => (AdvisorHead.Mood.Happy, Tr("Compared to them, our army is mighty!")),
			MilitaryReport.Counsel.TooCostly => (AdvisorHead.Mood.Sad, Tr("Unless our income grows, we won't be able to pay the army.")),
			MilitaryReport.Counsel.Camp => (AdvisorHead.Mood.Angry, TrFormat("{0} have been sighted near {1}!", TribeName(gameData, advice.Tribe), advice.City.name)),
			MilitaryReport.Counsel.SendSpies => (AdvisorHead.Mood.Angry, Tr("I suggest planting spies among our enemies. And among our allies, too!")),
			_ when advice.Unit != null => (AdvisorHead.Mood.Happy, TrFormat("I advise a stronger army. Our best choice at the moment: {0}.", TrName(advice.Unit.name))),
			_ => (AdvisorHead.Mood.Happy, Tr("It would do no harm to enlarge the army."))
		};
		_advisorHead.Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Military, mood, player.EraIndex());
		if (TouchUI.Enabled) text += "\n" + TrFormat("Unit support: {0} gold/turn", Support(player).cost);
		_dialogBoxLabel.Text = text;
	}

	private static string TribeName(GameData gameData, int? tribe) =>
		tribe is int t && t != BarbarianTribes.Nameless ? TrName(BarbarianTribes.Name(gameData, t)) : Localization.Tr("Barbarians");

	private void ShowForces(GameData gameData, Player player) {
		var (totalUnits, allowedUnits, unitSupportCost) = Support(player);
		if (TouchUI.Enabled) {
			TouchAdvisorReport.Military(GetParent<Advisors>(), background, player, Rival(gameData), totalUnits, allowedUnits);
			return;
		}
		_totalUnitsLabel.SetTextAndCenterLabel(TrFormat("Total Units\n{0}", totalUnits));
		_totalUnitsLabel.Position += new Vector2(-50, 0);
		_allowedUnitsLabel.SetTextAndCenterLabel(TrFormat("Allowed Units\n{0}", allowedUnits));
		_allowedUnitsLabel.Position += new Vector2(-50, 0);
		_unitSupportCostLabel.SetTextAndCenterLabel(TrFormat("Unit Support Cost\n{0} gold/turn", unitSupportCost));
		_unitSupportCostLabel.Position += new Vector2(-50, 0);
		FillLists(gameData, player, Rival(gameData));
	}
}
