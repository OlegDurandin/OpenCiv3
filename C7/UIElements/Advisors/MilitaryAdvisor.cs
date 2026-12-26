using C7Engine;
using C7GameData;
using Godot;
using System;
using static Localization;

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

		AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), Tr("MILITARY ADVISOR"));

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
	}

	public void ShowAdvisor() {
		Show();

		EngineStorage.ReadGameData((GameData gameData) => {
			Player player = gameData.GetFirstHumanPlayer();
			var (totalUnits, allowedUnits, unitSupportCost) = player.TotalUnitsAllowedUnitsAndSupportCost();

			if (TouchUI.Enabled) {
				_advisorHead.Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Military, AdvisorHead.Mood.Happy, player.EraIndex());
				_dialogBoxLabel.Text = TrFormat("Unit Support Cost\n{0} gold/turn", unitSupportCost);
				TouchAdvisorReport.Military(GetParent<Advisors>(), background, player, totalUnits, allowedUnits);
				return;
			}
			_totalUnitsLabel.SetTextAndCenterLabel(TrFormat("Total Units\n{0}", totalUnits));
			_totalUnitsLabel.Position += new Vector2(-50, 0);
			_allowedUnitsLabel.SetTextAndCenterLabel(TrFormat("Allowed Units\n{0}", allowedUnits));
			_allowedUnitsLabel.Position += new Vector2(-50, 0);
			_unitSupportCostLabel.SetTextAndCenterLabel(TrFormat("Unit Support Cost\n{0} gold/turn", unitSupportCost));
			_unitSupportCostLabel.Position += new Vector2(-50, 0);

			_advisorHead.Texture =
				AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Military, AdvisorHead.Mood.Happy, player.EraIndex());
		});
	}
}
