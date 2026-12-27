using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Collections.Generic;
using static Localization;

// The initial offer is read-only. Only a counterproposal opens the trading trees.
public partial class ProposalScreen : TextureRect {
	private readonly MsgShowTradeOffer proposal;
	private Diplomacy diplomacy;
	private ColorRect panel;
	private static readonly Color Ink = new("00666c");

	public ProposalScreen(MsgShowTradeOffer proposal) {
		this.proposal = proposal;
	}

	public override void _Ready() {
		diplomacy = GetParent<Diplomacy>();
		CustomMinimumSize = new Vector2(1024, 768);
		try {
			Texture = TextureLoader.Load("diplomacy.consider");
		} catch (ApplicationException) {
			// Standalone art only has the counteroffer. Its centre has the same layout.
			AddChild(new TextureRect {
				Texture = new AtlasTexture { Atlas = TextureLoader.Load("diplomacy.deal"), Region = new Rect2(277, 50, 479, 653) },
				Position = new Vector2(277, 50),
			});
		}
		EngineStorage.ReadGameData(CreateUI);
	}

	private void CreateUI(GameData data) {
		Player ai = proposal.aiPlayer;
		Player human = proposal.humanPlayer;
		string leader = LeaderWithTitle(ai.civilization);
		diplomacy.AddPortrait(this, ai, human, data);
		AddText(this, Diplomacy.CivNameWithAttitude(ai, human, data), new Rect2(304, 330, 424, 19), Ink, HorizontalAlignment.Center);
		string greeting = proposal.greeting != null ? Tr(proposal.greeting)
			: LeaderLines.Proposal(data, ai, human, proposal.aiGive, proposal.aiWant);
		var speech = AddText(this, greeting.Trim('"', '«', '»'), new Rect2(304, 347, 424, 74), Ink);

		AddTerms(TrFormat("{0} offers:", leader), proposal.aiGive, 316, HorizontalAlignment.Left);
		AddTerms(TrFormat("{0} wants:", leader), proposal.aiWant, 522, HorizontalAlignment.Right);
		AddAdvice(data, ai, human);

		var answers = Diplomacy.AddReplyList(this);
		Diplomacy.AddReply(answers, LeaderLines.Reply("USERACCEPT", ai, human, data, Tr("We accept your offer.")), () => {
			bool accepted = false;
			EngineStorage.ReadGameData(g => accepted = Diplomacy.TryExecuteDeal(g, human, ai, proposal.aiWant, proposal.aiGive));
			if (accepted) {
				diplomacy.ShowTalkScreenForPlayer(human.id, ai.id, afterDeal: true);
			} else {
				speech.Text = Tr("These terms are no longer acceptable.");
			}
		});
		Diplomacy.AddReply(answers, LeaderLines.Reply("USERREJECT", ai, human, data, Tr("That is impossible.")),
			() => diplomacy.ShowTalkScreenForPlayer(human.id, ai.id));
		Diplomacy.AddReply(answers, LeaderLines.Reply("USERCOUNTER", ai, human, data, Tr("Will you hear our counterproposal?")),
			() => diplomacy.ShowDealScreenForPlayer(human.id, ai.id, proposal.aiWant, proposal.aiGive));
		Diplomacy.AddReply(answers, LeaderLines.Reply("USEREXIT", ai, human, data, TrFormat("That's it. Goodbye, {0}", leader),
			word => word == "LEADER" ? leader : null), diplomacy.Hide);
	}

	private void AddTerms(string heading, TradeOffer offer, int x, HorizontalAlignment alignment) {
		var items = LeaderLines.Items(offer);
		if (offer.partOfPeaceTreaty) items.Insert(0, Tr("Peace Treaty"));
		if (offer.rightOfPassage) items.Add(Tr("Right of Passage"));
		if (offer.mutualProtection) items.Add(Tr("Mutual Protection Pact"));
		if (offer.allianceAgainst != null) items.Add(TrFormat("Military Alliance against {0}", TrName(offer.allianceAgainst.civilization.name)));
		if (offer.embargoAgainst != null) items.Add(TrFormat("Trade Embargo against {0}", TrName(offer.embargoAgainst.civilization.name)));
		AddText(this, heading, new Rect2(x, 439, 196, 19), Diplomacy.ReplyLink, alignment);
		AddText(this, string.Join("\n", items), new Rect2(x, 458, 196, 80), Colors.Black, alignment);
	}

	private void AddAdvice(GameData data, Player ai, Player human) {
		int theirs = CultureFlip.TotalCulture(ai);
		int ours = CultureFlip.TotalCulture(human);
		int balance = human.gold - (proposal.aiWant.gold ?? 0) + (proposal.aiGive.gold ?? 0);
		var advice = new List<string> {
			theirs > ours ? TrFormat("Our people admire the culture of {0}.", TrName(ai.civilization.name))
				: theirs < ours ? Tr("Our culture is more influential than theirs.") : Tr("Our cultures have equal influence."),
			balance == human.gold ? TrFormat("Treasury: {0} gold", human.gold)
				: TrFormat("Our treasury holds {0} gold. After the trade we will have {1}.", human.gold, balance),
		};
		if (proposal.aiWant.goldPerTurn > 0 || proposal.aiGive.goldPerTurn > 0 ||
				proposal.aiWant.resources.Count > 0 || proposal.aiGive.resources.Count > 0) {
			advice.Add(TrFormat("This trade will last {0} turns.", Trade.DealDuration(data)));
		}
		AddChild(new TextureRect {
			Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Foreign, AdvisorHead.Mood.Happy, human.EraIndex()),
			Position = new Vector2(848, -11), MouseFilter = MouseFilterEnum.Ignore,
		});
		var paper = Popup.CreateBackground(206, TouchUI.Enabled ? 132 : 102);
		paper.Position = new Vector2(807, 99);
		AddChild(paper);
		var comment = AddText(paper, advice[0], new Rect2(8, 6, 190, 72), Colors.Black);
		int index = 0;
		var next = Diplomacy.AddReply(paper, Tr("Next", "Diplomacy"), () => {
			index = (index + 1) % advice.Count;
			comment.Text = advice[index];
			comment.ScrollToLine(0);
		});
		next.Position = TouchUI.Enabled ? new(8, 80) : new(108, 80);
		next.Size = TouchUI.Enabled ? new(190, 44) : new(80, 19);
		if (TouchUI.Enabled) {
			var review = DealScreen.Key(this, Tr("Deal details"), Review);
			review.Position = new(807, 242);
			review.Size = new(206, 52);
		}
		next.Alignment = HorizontalAlignment.Right;
		next.AddThemeColorOverride("font_color", new Color("c31d12"));
	}

	internal bool ClosePanel() {
		if (panel == null) return false;
		panel.QueueFree();
		panel = null;
		return true;
	}

	// Reviewing an incoming offer must not enter negotiations or signal
	// that diplomacy has finished. The original proposal stays underneath.
	private void Review() {
		if (panel != null) return;
		var body = DealScreen.Sheet(this, 788, 498, out panel);
		DealScreen.Caption(body, Tr("Deal details"), 23);
		var columns = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		body.AddChild(columns);
		void Column(string heading, TradeOffer offer) {
			var scroll = new ScrollContainer {
				HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
				SizeFlagsHorizontal = SizeFlags.ExpandFill
			};
			columns.AddChild(scroll);
			var items = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
			scroll.AddChild(items);
			DealScreen.Terms(items, heading, offer);
		}
		Column(Tr("We receive"), proposal.aiGive);
		columns.AddChild(new VSeparator());
		Column(Tr("We Offer"), proposal.aiWant);
		long balance = (long)proposal.humanPlayer.gold - (proposal.aiWant.gold ?? 0) + (proposal.aiGive.gold ?? 0);
		DealScreen.Caption(body, TrFormat("Our treasury holds {0} gold. After the trade we will have {1}.", proposal.humanPlayer.gold, balance), 16);
		DealScreen.Key(body, Tr("Back"), () => ClosePanel());
	}

	private static RichTextLabel AddText(Control parent, string text, Rect2 bounds, Color color,
			HorizontalAlignment alignment = HorizontalAlignment.Left) {
		var label = new RichTextLabel {
			Text = text, Position = bounds.Position, Size = bounds.Size, HorizontalAlignment = alignment,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
		};
		label.AddThemeFontSizeOverride("normal_font_size", 14);
		label.AddThemeColorOverride("default_color", color);
		label.AddThemeConstantOverride("line_separation", -2);
		parent.AddChild(label);
		return label;
	}
}
