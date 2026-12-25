using C7Engine;
using C7GameData;
using Godot;
using System.Collections.Generic;
using static C7GameData.PlayerRelationship;
using static Localization;

// At a high level the deal screen has 4 parts; 2 "TradingTree"s per player, and
// 2 "TradeOfferUi"s per player.
//
// The trading tree is the far left and right parts of the screen, where sections
// can be collapsed (like technology, gold, etc). The trade offer ui is the part
// in the middle, where we show what is actually being offered.
//
// The basic idea is to have all the possible items present in both components,
// and then use the shared TradeOffer object to determine what is visible. So
// when a technology is clicked in the trading tree, it is added to the
// TradeOffer object, and then we refresh the UIs of the trading tree and the
// trade offer ui to swap the visibility.
//
// What the opponent says comes from Civ3's diplomacy.txt when it is there
// (see LeaderLines).
public partial class DealScreen : TextureRect {
	private ID humanPlayerId;
	private ID opponentPlayerId;

	Theme fontTheme = new();
	FontFile font = new();

	TradingTree opponentTree;
	TradingTree humanTree;

	TradeOfferUi opponentOfferUi;
	TradeOfferUi humanOfferUi;

	Button acceptDeal;
	Button demandTribute;
	Button whatWillYouGive;
	Button counterButton;
	(TradeOffer human, TradeOffer opponent)? draft;
	System.Action syncUis;
	Label opponentResponse;

	TradeOffer opponentOffer = new();
	TradeOffer humanOffer = new();

	public DealScreen(ID humanPlayer, ID opponentPlayer, TradeOffer humanGives, TradeOffer humanWants) {
		this.humanPlayerId = humanPlayer;
		this.opponentPlayerId = opponentPlayer;
		this.humanOffer = humanGives;
		this.opponentOffer = humanWants;
	}

	public override void _Ready() {
		this.CreateUI();
	}

	private void CreateUI() {
		// Load the font we'll use.
		//
		// We skip the cache so that we can change the size without affecting other
		// code using the same font.
		font = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf", null, ResourceLoader.CacheMode.Ignore);
		font.FixedSize = 13;
		fontTheme.DefaultFont = font;

		Theme blueFontTheme = new();
		blueFontTheme.DefaultFont = font;
		blueFontTheme.SetColor("font_color", "Label", Colors.Blue);

		this.Texture = TextureLoader.Load("diplomacy.deal");

		EngineStorage.ReadGameData((GameData gD) => {
			Player opponentPlayer = gD.players.Find(x => x.id == opponentPlayerId);
			Player humanPlayer = gD.players.Find(x => x.id == humanPlayerId);
			bool playersAtWar = AtWar(humanPlayer, opponentPlayer);
			GetParent<Diplomacy>().AddLeaderHeadAndLabel(this, opponentPlayer, humanPlayer, gD, fontTheme);

			// Figure out which technologies can be traded by each player, if any.
			List<Tech> techsOpponentCanTrade = gD.techs.FindAll(x => {
				return opponentPlayer.knownTechs.Contains(x.id) && !humanPlayer.knownTechs.Contains(x.id);
			});
			List<Tech> techsHumanCanTrade = gD.techs.FindAll(x => {
				return humanPlayer.knownTechs.Contains(x.id) && !opponentPlayer.knownTechs.Contains(x.id);
			});
			TradeItems opponentItems = new(gD, opponentPlayer, humanPlayer, techsOpponentCanTrade);
			TradeItems humanItems = new(gD, humanPlayer, opponentPlayer, techsHumanCanTrade);

			// Left hand side UI components.
			opponentTree = new TradingTree(fontTheme, opponentItems, opponentOffer, playersAtWar);
			AddChild(opponentTree);
			opponentTree.Position = new Vector2(45, 220);

			Label weWant = new();
			weWant.Text = Tr("We Want");
			weWant.SetPosition(new Vector2(320, 440));
			weWant.Theme = blueFontTheme;
			AddChild(weWant);

			opponentOfferUi = new(fontTheme, opponentItems, opponentOffer, playersAtWar, HorizontalAlignment.Left);
			AddChild(opponentOfferUi);
			opponentOfferUi.Position = new Vector2(314, 453);

			// Right hand side UI components.
			humanTree = new TradingTree(fontTheme, humanItems, humanOffer, playersAtWar);
			AddChild(humanTree);
			humanTree.Position = new Vector2(789, 220);

			Label weOffer = new();
			weOffer.Text = Tr("We Offer");
			weOffer.SetPosition(new Vector2(527, 440));
			weOffer.Size = new Vector2(190, 18);
			weOffer.HorizontalAlignment = HorizontalAlignment.Right;
			weOffer.Theme = blueFontTheme;
			AddChild(weOffer);

			humanOfferUi = new(fontTheme, humanItems, humanOffer, playersAtWar, HorizontalAlignment.Right);
			AddChild(humanOfferUi);
			humanOfferUi.Position = new Vector2(527, 453);

			syncUis = () => {
				opponentTree.RefreshUiForOffer();
				humanTree.RefreshUiForOffer();
				opponentOfferUi.RefreshUiForOffer();
				humanOfferUi.RefreshUiForOffer();
			};

			void Edited() {
				draft = null;
				syncUis();
				UpdateText();
			}
			opponentTree.HandleClicks(humanTree, Edited);
			humanTree.HandleClicks(opponentTree, Edited);
			humanOfferUi.HandleClicks(opponentOfferUi, Edited);
			opponentOfferUi.HandleClicks(humanOfferUi, Edited);

			// Add the buttons at the bottom.
			acceptDeal = new();
			acceptDeal.Text = LeaderLines.Reply("USEROFFER", opponentPlayer, humanPlayer, gD, Tr("\"Will you accept this deal?\""));
			acceptDeal.SetPosition(new Vector2(512 - 205, 650));
			acceptDeal.Theme = fontTheme;
			acceptDeal.Pressed += AttemptDeal;
			AddChild(acceptDeal);

			// Asking for something while offering nothing can be a demand.
			demandTribute = new();
			demandTribute.Text = LeaderLines.Reply("USERTHREAT", opponentPlayer, humanPlayer, gD, Tr("\"Give us this, or else!\""));
			demandTribute.SetPosition(new Vector2(512 + 25, 650));
			demandTribute.Theme = fontTheme;
			demandTribute.Pressed += DemandTribute;
			demandTribute.Visible = false;
			AddChild(demandTribute);

			// Asking the opponent to fill in one side of the table.
			whatWillYouGive = new();
			whatWillYouGive.Text = Tr("\"What will you give us for this?\"");
			whatWillYouGive.SetPosition(new Vector2(512 + 25, 650));
			whatWillYouGive.Theme = fontTheme;
			whatWillYouGive.Pressed += () => AskForCounterOffer(opponentFillsTheirSide: true);
			whatWillYouGive.Visible = false;
			AddChild(whatWillYouGive);

			counterButton = new();
			counterButton.SetPosition(new Vector2(512 + 25, 670));
			counterButton.Theme = fontTheme;
			counterButton.Pressed += () => AskForCounterOffer(opponentFillsTheirSide: false);
			counterButton.Visible = false;
			AddChild(counterButton);

			Button goodbye = new();
			goodbye.Text = LeaderLines.Reply("USERNEVERMIND", opponentPlayer, humanPlayer, gD, Tr("\"Never mind...\""));
			goodbye.SetPosition(new Vector2(512 - 205, 670));
			goodbye.Theme = fontTheme;
			goodbye.Pressed += () => { GetParent<Diplomacy>().Hide(); };
			AddChild(goodbye);

			// And the text from the opponent, if they reject a deal.
			opponentResponse = new();
			opponentResponse.Text = LeaderLines.Say("AIPROPOSALRESPONSE", opponentPlayer, humanPlayer, gD, Tr("\"Let's get down to business...\""));
			opponentResponse.SetPosition(new Vector2(512 - 205, 345));
			opponentResponse.CustomMinimumSize = new Vector2(410, 0);
			opponentResponse.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			opponentResponse.Theme = fontTheme;
			AddChild(opponentResponse);
		});
		syncUis();
		UpdateText();
	}

	private void AttemptDeal() {
		// TODO: This seems to be only usage of UIGameDataAccess that mutates
		// state - can this be a message instead?
		EngineStorage.ReadGameData((GameData gD) => {
			Player opponentPlayer = gD.players.Find(x => x.id == opponentPlayerId);
			Player humanPlayer = gD.players.Find(x => x.id == humanPlayerId);

			// If the deal is acceptable, execute it and go back to the previous
			// screen.
			if (Diplomacy.TryExecuteDeal(gD, humanPlayer, opponentPlayer, humanOffer, opponentOffer)) {
				GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId, afterDeal: true);
			} else {
				opponentResponse.Text = Response(gD, opponentPlayer, humanPlayer);
			}
		});
	}

	private void DemandTribute() {
		EngineStorage.ReadGameData((GameData gD) => {
			Player opponentPlayer = gD.players.Find(x => x.id == opponentPlayerId);
			Player humanPlayer = gD.players.Find(x => x.id == humanPlayerId);
			if (Tribute.DemandFromAI(gD, humanPlayer, opponentPlayer, opponentOffer)) {
				GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId,
					reply: Tr("Take what you demanded. We will remember this."));
			} else if (AtWar(humanPlayer, opponentPlayer)) {
				GetParent<Diplomacy>().Hide();
			} else {
				string refusal = LeaderLines.Say("AIREJECTTHREAT", opponentPlayer, humanPlayer, gD,
					Tr("\"We will not be intimidated!\""));
				GetParent<Diplomacy>().ShowTalkScreenForPlayer(humanPlayerId, opponentPlayerId, reply: refusal);
			}
		});
	}

	private void AskForCounterOffer(bool opponentFillsTheirSide) {
		if (draft.HasValue) {
			humanOffer.ReplaceWith(draft.Value.human);
			opponentOffer.ReplaceWith(draft.Value.opponent);
			draft = null;
		} else {
			EngineStorage.ReadGameData(gD => {
				Player ai = gD.players.Find(x => x.id == opponentPlayerId);
				Player human = gD.players.Find(x => x.id == humanPlayerId);
				TradeOffer bid = new();
				TradeOffer ask = new();
				bid.ReplaceWith(humanOffer);
				ask.ReplaceWith(opponentOffer);
				if (humanOffer.partOfPeaceTreaty || (!humanOffer.IsEmpty() && !opponentOffer.IsEmpty())) {
					var quote = Negotiation.CounterOffer(gD, ai, human, bid, ask);
					if (!quote.HasValue) {
						opponentResponse.Text = Tr("We cannot agree on a price for these terms.");
						return;
					}
					humanOffer.ReplaceWith(quote.Value.otherGives);
					opponentOffer.ReplaceWith(quote.Value.aiGives);
				} else {
					TradeOffer counter = opponentFillsTheirSide
						? Negotiation.WhatWillYouGive(gD, ai, human, bid)
						: Negotiation.WhatDoYouWant(gD, ai, human, ask);
					if (counter == null) {
						opponentResponse.Text = LeaderLines.Say("AINOCOUNTERPEACE", ai, human, gD, opponentFillsTheirSide
							? Tr("\"We have nothing to offer for that.\"")
							: Tr("\"You have nothing that would be enough.\""));
						return;
					}
					(opponentFillsTheirSide ? opponentOffer : humanOffer).ReplaceWith(counter);
				}
				draft = (bid, ask);
			});
			if (!draft.HasValue) {
				return;
			}
		}
		syncUis();
		UpdateText();
	}

	// What the opponent says about the deal on the table.
	private string Response(GameData gD, Player opponentPlayer, Player humanPlayer) {
		bool peace = humanOffer.partOfPeaceTreaty || opponentOffer.partOfPeaceTreaty;
		if (peace && AtWar(opponentPlayer, humanPlayer) && PeaceTalks.Price(opponentPlayer, humanPlayer, gD) == null) {
			return LeaderLines.Say("AINOPEACETREATY", opponentPlayer, humanPlayer, gD, Tr("\"We are not ready to make peace.\""));
		}
		if (!peace && humanOffer.IsEmpty() && !humanOffer.HasAgreements() && opponentOffer.IsEmpty() && !opponentOffer.HasAgreements()) {
			return LeaderLines.Say("AIPROPOSALRESPONSE", opponentPlayer, humanPlayer, gD, Tr("\"Let's get down to business...\""));
		}
		if (opponentPlayer.WouldAcceptDealFrom(gD, humanPlayer, humanOffer, opponentOffer)) {
			return LeaderLines.Say("AIWILLACCEPT", opponentPlayer, humanPlayer, gD, Tr("\"This deal is acceptable.\""));
		}
		if (Reputation.RefusesCredit(opponentPlayer, humanPlayer, humanOffer, opponentOffer)) {
			return LeaderLines.Say("AIREJECTBROKENDEAL", opponentPlayer, humanPlayer, gD,
				Tr("\"You have broken your word before. We want payment now, not promises.\""));
		}
		return LeaderLines.Say(RejectionSection(gD, opponentPlayer, humanPlayer), opponentPlayer, humanPlayer, gD,
			Tr("\"We will not accept this deal.\""));
	}

	// Civ3's leaders turn a deal down more or less firmly by how far it falls
	// short: a little, about half, or by far; and flatly what they won't do
	// at any price.
	private string RejectionSection(GameData gD, Player opponentPlayer, Player humanPlayer) {
		int offered = humanOffer.GoldEquivalentFor(gD, opponentPlayer);
		int needed = opponentOffer.GoldEquivalentFor(gD, opponentPlayer);
		int? margin = Negotiation.RequiredMargin(gD, opponentPlayer, humanPlayer, humanOffer, opponentOffer);
		if (!margin.HasValue) {
			return "AITOTALREJECT";
		}
		needed += margin.Value;
		double share = needed <= 0 ? 1 : (double)offered / needed;
		return share >= 0.75 ? "AIWEAKREJECT" : share >= 0.4 ? "AINEUTRALREJECT" : "AISTRONGREJECT";
	}

	private void UpdateText() {
		EngineStorage.ReadGameData((GameData gD) => {
			Player opponentPlayer = gD.players.Find(x => x.id == opponentPlayerId);
			Player humanPlayer = gD.players.Find(x => x.id == humanPlayerId);

			opponentResponse.Text = Response(gD, opponentPlayer, humanPlayer);
			bool atPeace = !AtWar(humanPlayer, opponentPlayer);
			bool weAskSomething = !opponentOffer.IsEmpty() || opponentOffer.HasAgreements();
			demandTribute.Visible = atPeace && humanOffer.IsEmpty() && !humanOffer.HasAgreements()
				&& !opponentOffer.IsEmpty() && !opponentOffer.HasAgreements();
			demandTribute.Disabled = !Tribute.CanDemand(gD, humanPlayer, opponentPlayer) || !Tribute.IsSingleDemand(opponentOffer);
			demandTribute.TooltipText = !Tribute.IsSingleDemand(opponentOffer)
				? Tr("Demand one immediate payment or item.")
				: demandTribute.Disabled ? Tr("A treaty or a recent ultimatum prevents this demand.")
				: Tr("Threats damage relations and may provoke war.");
			bool quotePrice = humanOffer.partOfPeaceTreaty || (!humanOffer.IsEmpty() && !opponentOffer.IsEmpty());
			acceptDeal.Disabled = !humanOffer.partOfPeaceTreaty && humanOffer.IsEmpty() && !weAskSomething;
			whatWillYouGive.Visible = !draft.HasValue && atPeace && !humanOffer.IsEmpty() && opponentOffer.IsEmpty();
			counterButton.Visible = draft.HasValue || quotePrice || (atPeace && weAskSomething && humanOffer.IsEmpty());
			counterButton.Text = draft.HasValue ? Tr("Restore my offer")
				: quotePrice ? Tr("Your counteroffer?") : Tr("\"What do you want for this?\"");
		});
	}
}
