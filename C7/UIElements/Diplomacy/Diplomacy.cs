using Godot;
using System;
using C7GameData;
using C7Engine;
using Serilog;
using ConvertCiv3Media;
using System.Collections.Generic;
using static Localization;


// A container for all the diplomacy-related screens that aren't simple popups.
public partial class Diplomacy : CenterContainer {
	private ILogger log = LogManager.ForContext<Diplomacy>();

	[Export]
	public PopupOverlay popupOverlay;

	private TalkScreen talkScreen;
	private DealScreen dealScreen;

	public override void _Ready() {
		this.Hide();
		Hidden += () => { new MsgDiplomacyCompleted().send(); };
	}

	private void RemoveOtherScreens() {
		if (talkScreen != null) {
			RemoveChild(talkScreen);
			talkScreen.QueueFree();
			talkScreen = null;
		}
		if (dealScreen != null) {
			RemoveChild(dealScreen);
			dealScreen.QueueFree();
			dealScreen = null;
		}
	}

	public void ShowDealScreenForPlayer(ID humanPlayer, ID opponentPlayer) {
		ShowDealScreenForPlayer(humanPlayer, opponentPlayer, new TradeOffer(), new TradeOffer());
	}

	public void ShowDealScreenForPlayer(ID humanPlayer, ID opponentPlayer, TradeOffer humanGives, TradeOffer humanWants, string greeting = null,
			bool aiProposes = false) {
		RemoveOtherScreens();

		dealScreen = new DealScreen(humanPlayer, opponentPlayer, humanGives, humanWants, greeting, aiProposes);
		AddChild(dealScreen);
		this.Show();
	}

	public void ShowTalkScreenForPlayer(ID humanPlayer, ID opponentPlayer, bool afterDeal = false) {
		RemoveOtherScreens();

		GameData gd = EngineStorage.gameData;

		Player opponent = gd.players.Find(x => x.id == opponentPlayer);
		Player human = gd.players.Find(x => x.id == humanPlayer);
		if (!opponent.WillAcceptCommunicationFrom(human, gd.turn)) {
			new MsgRefuseContact(opponentPlayer).send();
			return;
		}

		talkScreen = new TalkScreen(humanPlayer, opponentPlayer, afterDeal);
		AddChild(talkScreen);
		this.Show();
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

	public void AddLeaderHeadAndLabel(TextureRect node, Player player, Player human, GameData gameData, Theme fontTheme) {
		ColorRect headBackground = new();
		headBackground.Color = Colors.Black;
		headBackground.Size = new Vector2(200, 240);
		headBackground.SetPosition(new Vector2(512 - 100, 59));
		node.AddChild(headBackground);

		TextureRect leaderHead = new();
		leaderHead.Texture = LeaderHead.Load(player, human, gameData);
		leaderHead.Scale = new Vector2(1.7f, 1.7f);
		leaderHead.SetPosition(new Vector2(512 - (115 * 1.7f) / 2, 59 + 120 - (115 * 1.7f) / 2));
		node.AddChild(leaderHead);

		string civNameText = CivNameWithAttitude(player, human, gameData);
		Label civName = new();
		civName.SetPosition(new Vector2(0, 330));
		node.AddChild(civName);
		civName.Theme = fontTheme;
		civName.SetTextAndCenterLabel(civNameText);
	}
}
