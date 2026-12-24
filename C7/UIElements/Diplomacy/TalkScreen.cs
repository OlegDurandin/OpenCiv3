using C7Engine;
using C7GameData;
using Godot;
using static Localization;

public partial class TalkScreen : TextureRect {
	private ID humanPlayerId;
	private ID opponentPlayerId;

	Theme fontTheme = new();
	FontFile font = new();

	// Whether we come back here after making a deal.
	private bool afterDeal;
	private readonly string reply;

	public TalkScreen(ID humanPlayer, ID opponentPlayer, bool afterDeal = false, string reply = null) {
		this.humanPlayerId = humanPlayer;
		this.opponentPlayerId = opponentPlayer;
		this.afterDeal = afterDeal;
		this.reply = reply;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	// What the leader says on meeting us: Civ3's line for war, alliance or
	// peace when there is one, else ours by how it feels about us.
	private static string Greeting(Player leader, Player human, GameData gameData, bool afterDeal) {
		string ours = OurGreeting(leader, human, gameData);
		if (afterDeal) {
			return LeaderLines.Say("AIUNDERSTANDRESPONSE", leader, human, gameData, ours);
		}
		if (PlayerRelationship.AtWar(leader, human)) {
			return LeaderLines.Say("AIWARGREETINGS", leader, human, gameData, ours);
		}
		Player enemy = LeaderLines.AllianceEnemy(gameData, leader, human);
		if (enemy != null) {
			return LeaderLines.Say("AIALLIANCEGREETINGS", leader, human, gameData, ours, enemy: enemy);
		}
		return LeaderLines.Say("AIPEACEGREETINGS", leader, human, gameData, ours);
	}

	private static string OurGreeting(Player leader, Player human, GameData gameData) {
		if (PlayerRelationship.AtWar(leader, human)) {
			return Localization.Tr("\"We have nothing to say to you, unless you have come to talk of peace.\"");
		}
		return Attitude.Of(leader, human, gameData) switch {
			Attitude.Band.Gracious => Localization.Tr("\"Welcome, my friend! What can we do for you?\""),
			Attitude.Band.Polite => Localization.Tr("\"Greetings. We are glad to see you.\""),
			Attitude.Band.Cautious => Localization.Tr("\"What brings you here?\""),
			Attitude.Band.Annoyed => Localization.Tr("\"Make it quick. Our patience with you is short.\""),
			_ => Localization.Tr("\"You dare show your face here? Speak, and be gone!\""),
		};
	}

	private void CreateUI() {
		// Load the font we'll use.
		//
		// We skip the cache so that we can change the size without affecting other
		// code using the same font.
		font = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf", null, ResourceLoader.CacheMode.Ignore);
		font.FixedSize = 14;
		fontTheme.DefaultFont = font;

		this.Texture = TextureLoader.Load("diplomacy.offer");

		string civNameText = "";
		string leaderName = "";
		string greeting = "";
		string proposeText = "";
		string goodbyeText = "";
		EngineStorage.ReadGameData((GameData gD) => {
			Player opponentPlayer = gD.players.Find(x => x.id == opponentPlayerId);
			Player humanPlayer = gD.players.Find(x => x.id == humanPlayerId);
			GetParent<Diplomacy>().AddLeaderHeadAndLabel(this, opponentPlayer, humanPlayer, gD, fontTheme);
			civNameText = Diplomacy.CivNameWithAttitude(opponentPlayer, humanPlayer, gD);
			leaderName = TrName(opponentPlayer.civilization.leader);
			greeting = reply ?? Greeting(opponentPlayer, humanPlayer, gD, afterDeal);
			proposeText = LeaderLines.Reply("USERPROPOSAL", opponentPlayer, humanPlayer, gD,
				Tr("We would like to propose a deal..."), word => word == "LEADER" ? leaderName : null);
			goodbyeText = LeaderLines.Reply("USEREXIT", opponentPlayer, humanPlayer, gD,
				TrFormat("That's it. Goodbye, {0}", leaderName), word => word == "LEADER" ? leaderName : null);
		});

		Label greetingLabel = new();
		greetingLabel.Text = greeting;
		greetingLabel.SetPosition(new Vector2(512 - 205, 365));
		greetingLabel.CustomMinimumSize = new Vector2(410, 0);
		greetingLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		greetingLabel.Theme = fontTheme;
		AddChild(greetingLabel);

		// The choices start below the greeting; with many agreements to
		// cancel, there are enough of them to fill the panel.
		int offset = 425;
		int gap = 20;

		Button proposeDeal = new();
		proposeDeal.FocusMode = Control.FocusModeEnum.None;
		proposeDeal.Text = proposeText;
		proposeDeal.SetPosition(new Vector2(512 - 205, offset));
		proposeDeal.Theme = fontTheme;
		proposeDeal.Pressed += () => {
			GetParent<Diplomacy>().ShowDealScreenForPlayer(humanPlayerId, opponentPlayerId);
		};
		AddChild(proposeDeal);
		offset += gap;

		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (Treaties.CanEstablishEmbassy(human, opponent, gD)) {
				Button embassy = new();
				embassy.FocusMode = Control.FocusModeEnum.None;
				embassy.Text = TrFormat("We wish to establish an embassy ({0} gold).", Treaties.EmbassyCost(human, opponent));
				embassy.SetPosition(new Vector2(512 - 205, offset));
				embassy.Theme = fontTheme;
				embassy.Pressed += () => {
					EngineStorage.ReadGameData((GameData data) => {
						Treaties.EstablishEmbassy(data.GetPlayer(humanPlayerId), data.GetPlayer(opponentPlayerId), data);
					});
					GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId);
				};
				AddChild(embassy);
				offset += gap;
			}
		});

		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (Trespass.VisibleTrespassers(human, opponent).Count > 0) {
				Button leave = new();
				leave.FocusMode = Control.FocusModeEnum.None;
				leave.Text = Tr("Withdraw your troops from our territory!");
				leave.SetPosition(new Vector2(512 - 205, offset));
				leave.Theme = fontTheme;
				leave.Pressed += () => {
					bool withdrew = true;
					EngineStorage.ReadGameData((GameData data) => {
						withdrew = Trespass.AskAIToLeave(data, data.GetPlayer(humanPlayerId), data.GetPlayer(opponentPlayerId));
					});
					if (withdrew) {
						GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId,
							reply: Tr("We have ordered our troops to leave your territory."));
					} else {
						GetParent<Diplomacy>().Hide();
					}
				};
				AddChild(leave);
				offset += gap;
			}
		});

		// Agreements whose term is up can be cancelled freely; cancelling one
		// sooner breaks it.
		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (!Treaties.CanCancel(gD, human, opponent)) {
				return;
			}
			foreach (MultiTurnDeal agreement in Treaties.AgreementsBetween(human, opponent)) {
				string label = Diplomacy.AgreementLabel(Treaties.OfferFor(agreement, gD));
				Button cancel = new();
				cancel.FocusMode = Control.FocusModeEnum.None;
				cancel.Text = Treaties.CancellingBreaksIt(agreement, gD.turn)
					? TrFormat("We are cancelling this agreement before its term is up: {0}.", label)
					: TrFormat("We wish to cancel this agreement: {0}.", label);
				cancel.SetPosition(new Vector2(512 - 205, offset));
				cancel.Theme = fontTheme;
				cancel.Pressed += () => {
					EngineStorage.ReadGameData((GameData data) => {
						Treaties.Cancel(data, data.GetPlayer(humanPlayerId), data.GetPlayer(opponentPlayerId), agreement);
					});
					GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId);
				};
				AddChild(cancel);
				offset += gap;
			}
		});

		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (!gD.AreInLockedPeace(human, opponent) && !PlayerRelationship.AtWar(human, opponent)) {
				Button declareWar = new();
				declareWar.FocusMode = Control.FocusModeEnum.None;
				declareWar.Text = LeaderLines.Reply("USERWAR", opponent, human, gD, Tr("That's it! Prepare for WAR!"));
				declareWar.SetPosition(new Vector2(512 - 205, offset));
				declareWar.Theme = fontTheme;
				declareWar.Pressed += DeclareWar;
				AddChild(declareWar);
			} else {
				Button tradeWorldMaps = new();
				tradeWorldMaps.FocusMode = Control.FocusModeEnum.None;
				tradeWorldMaps.Text = LeaderLines.Reply("USERMAPTRADE", opponent, human, gD, Tr("Care to trade World Maps?"));
				tradeWorldMaps.SetPosition(new Vector2(512 - 205, offset));
				tradeWorldMaps.Theme = fontTheme;
				tradeWorldMaps.Pressed += TradeWorldMaps;
				AddChild(tradeWorldMaps);
			}
			offset += gap;
		});

		Button goodbye = new();
		goodbye.FocusMode = Control.FocusModeEnum.None;
		goodbye.Text = goodbyeText;
		goodbye.SetPosition(new Vector2(512 - 205, offset));
		goodbye.Theme = fontTheme;
		goodbye.Pressed += () => { GetParent<Diplomacy>().Hide(); };
		AddChild(goodbye);
	}

	private void DeclareWar() {
		new MsgDiplomacyWarDeclarationConfirmation(
			EngineStorage.uiControllerID,
			opponentPlayerId,
			() => {
				GetParent<Diplomacy>().Hide();
			}).send();
	}

	private void TradeWorldMaps() {
		var weGive = new TradeOffer();
		var theyGive = new TradeOffer();
		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			weGive.worldMap = Trade.CanGiveWorldMap(human, opponent);
			theyGive.worldMap = Trade.CanGiveWorldMap(opponent, human);
		});
		GetParent<Diplomacy>().ShowDealScreenForPlayer(humanPlayerId, opponentPlayerId, weGive, theyGive);
	}
}
