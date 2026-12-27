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

	// On a touch screen the replies are finger-sized rows of a list.
	private const int TOUCH_ROW = 45;
	private int nextChoice = 425;
	private ScrollContainer touchList;
	private VBoxContainer touchChoices;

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
		if (TouchUI.Enabled) {
			touchList = new ScrollContainer {
				Position = new Vector2(304, 440),
				HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			};
			TouchUI.SetRowHeight(touchList, TOUCH_ROW);
			touchChoices = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
			touchChoices.AddThemeConstantOverride("separation", 0);
			touchList.AddChild(touchChoices);
			AddChild(touchList);
		}

		AddChoice(proposeText, () => {
			GetParent<Diplomacy>().ShowDealScreenForPlayer(humanPlayerId, opponentPlayerId);
		});

		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (Treaties.CanEstablishEmbassy(human, opponent, gD)) {
				AddChoice(TrFormat("We wish to establish an embassy ({0} gold).", Treaties.EmbassyCost(human, opponent)), () => {
					EngineStorage.ReadGameData((GameData data) => {
						Treaties.EstablishEmbassy(data.GetPlayer(humanPlayerId), data.GetPlayer(opponentPlayerId), data);
					});
					GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId);
				});
			}
		});

		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (Trespass.VisibleTrespassers(human, opponent).Count > 0) {
				AddChoice(Tr("Withdraw your troops from our territory!"), () => {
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
				});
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
				bool breaks = Treaties.CancellingBreaksIt(agreement, gD.turn);
				string text = breaks
					? TrFormat("We are cancelling this agreement before its term is up: {0}.", label)
					: TrFormat("We wish to cancel this agreement: {0}.", label);
				string question = breaks
					? TrFormat("If we cancel this agreement now, we break our word and the other nations will trust us less: {0}. Are you sure?", label)
					: TrFormat("Shall we cancel this agreement: {0}?", label);
				AddChoice(text, () => new MsgConfirmCancelAgreement(question, () => CancelAgreement(agreement)).send());
			}
		});

		EngineStorage.ReadGameData((GameData gD) => {
			Player human = gD.GetPlayer(humanPlayerId);
			Player opponent = gD.GetPlayer(opponentPlayerId);
			if (!gD.AreInLockedPeace(human, opponent) && !PlayerRelationship.AtWar(human, opponent)) {
				AddChoice(LeaderLines.Reply("USERWAR", opponent, human, gD, Tr("That's it! Prepare for WAR!")), DeclareWar);
			} else {
				AddChoice(LeaderLines.Reply("USERMAPTRADE", opponent, human, gD, Tr("Care to trade World Maps?")), TradeWorldMaps);
			}
		});

		AddChoice(goodbyeText, () => { GetParent<Diplomacy>().Hide(); });

		if (touchList != null) {
			// The painted sheet has room for two such rows. Lay a longer one
			// over it, as long as the replies need and the screen allows.
			const int top = 327, bottom = 760;
			float height = Mathf.Min(touchChoices.GetChildCount() * TOUCH_ROW, bottom - 12 - touchList.Position.Y);
			touchList.Size = new Vector2(424, height);
			var paper = Popup.CreateBackground(436, (int)(touchList.Position.Y + height + 12) - top);
			paper.Position = new Vector2(298, top);
			AddChild(paper);
			MoveChild(paper, 0);
		}
	}

	private void AddChoice(string text, System.Action action) {
		if (touchChoices != null) {
			Diplomacy.AddReply(touchChoices, text, action);
			return;
		}
		Button choice = new() {
			FocusMode = Control.FocusModeEnum.None, Text = text, Theme = fontTheme,
			Position = new Vector2(512 - 205, nextChoice),
		};
		choice.Pressed += action;
		AddChild(choice);
		nextChoice += 20;
	}

	private void CancelAgreement(MultiTurnDeal agreement) {
		EngineStorage.ReadGameData((GameData data) => {
			Treaties.Cancel(data, data.GetPlayer(humanPlayerId), data.GetPlayer(opponentPlayerId), agreement);
		});
		GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId);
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
