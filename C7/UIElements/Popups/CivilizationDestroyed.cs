using Godot;
using System;
using System.Diagnostics;
using C7GameData;
using Serilog;
using static Localization;

public partial class CivilizationDestroyed : Popup {
	string civNoun = "";

	public CivilizationDestroyed(Civilization civ) {
		alignment = BoxContainer.AlignmentMode.End;
		margins = new Margins(right: 10);
		civNoun = Localization.TrNoun(civ);
	}

	public override void _Ready() {
		base._Ready();

		//Dimensions are 530x260 (roughly).
		//The top 110 px are for the advisor.
		AddTexture(530, 260);

		TextureRect advisorHead = new() {
			Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Military, AdvisorHead.Mood.Happy, eraIndex: 0),
		};
		//Appears at 400, 110 in game, but leftmost 25px are transparent with default graphics
		advisorHead.SetPosition(new Vector2(375, 0));
		AddChild(advisorHead);

		AddBackground(530, 150, 110);
		AddHeader(Tr("Military Advisor"), 120);

		Label message = new() {
			Text = TrFormat("The {0} have been destroyed.", civNoun)
		};
		message.SetPosition(new Vector2(25, 170));
		AddChild(message);

		AddButton(Tr("Very well."), 215, ContinueAction);
	}

	private void ContinueAction() {
		GetParent().EmitSignal("HidePopup");
	}
}
