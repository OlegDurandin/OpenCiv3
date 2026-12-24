using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using Serilog;
using static Localization;

// What the leaders (and we) say on the diplomacy screens, in the words of
// Civ3's Text/diplomacy.txt: a line by the leader's civilization, by who is
// stronger and by how the leader feels about us. The file is in the language
// of the user's Civ3, so it is used only when the game is shown in that
// language; otherwise, and for anything the file has no line for, our own
// wording stands.
public static class LeaderLines {
	private static readonly ILogger log = LogManager.ForContext<Diplomacy>();
	private static readonly Random random = new();

	private static DiplomacyText text;
	private static bool loaded;

	private static DiplomacyText Text() {
		if (!loaded) {
			loaded = true;
			try {
				text = DiplomacyText.Load(Util.Civ3MediaPath("Text/diplomacy.txt"));
			} catch (Exception e) {
				log.Information($"No Civ3 diplomacy text, the leaders use our own lines: {e.Message}");
			}
		}
		if (text == null) {
			return null;
		}
		string locale = TranslationServer.GetLocale();
		return locale.StartsWith(text.Language, StringComparison.OrdinalIgnoreCase) ? text : null;
	}

	// The line from the section, in quotes, or the fallback. extra fills the
	// placeholders the file leaves to the situation, like GET for what the
	// leader wants, by their word.
	public static string Say(string section, Player ai, Player human, GameData gameData, string fallback,
			Player enemy = null, Func<string, string> extra = null) {
		string line = Line(section, ai, human, gameData, enemy, extra);
		return line != null ? TrFormat("\"{0}\"", line) : fallback;
	}

	// What we say: the same, without quotes, as our buttons have them.
	public static string Reply(string section, Player ai, Player human, GameData gameData, string fallback,
			Func<string, string> extra = null) {
		return Line(section, ai, human, gameData, null, extra) ?? fallback;
	}

	private static string Line(string section, Player ai, Player human, GameData gameData, Player enemy,
			Func<string, string> extra) {
		DiplomacyText t = Text();
		if (t == null || ai == null || human == null) {
			return null;
		}
		bool russian = t.Language == "ru";
		return t.Pick(section, CivIndex(gameData, ai.civilization), Power(ai, human), MoodOf(ai, human, gameData), random,
			(word, role) => role switch {
				DiplomacyText.Role.AIName => TrName(ai.civilization.leader),
				DiplomacyText.Role.PlayerName => TrName(human.civilization.leader),
				DiplomacyText.Role.AICiv => TrName(ai.civilization.name),
				DiplomacyText.Role.PlayerCiv => TrName(human.civilization.name),
				DiplomacyText.Role.EnemyCiv => enemy == null ? null : TrName(enemy.civilization.name),
				DiplomacyText.Role.AIPeople => People(word, ai.civilization, russian),
				DiplomacyText.Role.PlayerPeople => People(word, human.civilization, russian),
				_ => extra?.Invoke(word),
			});
	}

	// The file has a block per civilization in the order of the rules,
	// without the barbarians.
	private static int CivIndex(GameData gameData, Civilization civ) {
		int index = 0;
		foreach (Civilization c in gameData.Civilizations) {
			if (c.name == civ?.name) {
				return index;
			}
			if (!c.isBarbarian) {
				++index;
			}
		}
		return -1;
	}

	// Whether the leader is weaker than us, about as strong, or stronger:
	// half as strong or less, or twice as strong or more, counts.
	private static int Power(Player ai, Player human) {
		double ratio = Tribute.StrengthRatio(ai, human);
		if (double.IsNaN(ratio)) {
			return DiplomacyText.Even;
		}
		return ratio <= -1 ? DiplomacyText.Weaker : ratio >= 1 ? DiplomacyText.Stronger : DiplomacyText.Even;
	}

	private static int MoodOf(Player ai, Player human, GameData gameData) {
		return Attitude.Of(ai, human, gameData) switch {
			Attitude.Band.Gracious or Attitude.Band.Polite => DiplomacyText.Friendly,
			Attitude.Band.Cautious => DiplomacyText.Neutral,
			_ => DiplomacyText.Hostile,
		};
	}

	// "$CIVADJ" is the people as an adjective, "$CIVNOUN" as a noun. The
	// Russian file puts the adjective in the plural ("римские подданные")
	// and writes the people's names in lower case mid-sentence.
	private static string People(string word, Civilization civ, bool russian) {
		if (word == "CIVNOUN") {
			string noun = TrNoun(civ);
			return russian ? LowerFirst(noun) : noun;
		}
		if (!russian) {
			return TrAdjective(civ);
		}
		string people = TrPeople(civ);
		return people == civ?.adjective ? null : people;
	}

	private static string LowerFirst(string s) {
		return string.IsNullOrEmpty(s) ? s : char.ToLower(s[0]) + s.Substring(1);
	}

	// What the leader asks for or offers, for the file's $GET, $GIVE and the like.
	public static List<string> Items(TradeOffer offer) {
		List<string> items = new();
		if (offer.gold is int gold && gold > 0) {
			items.Add(TrPlural("{0} gold piece", "{0} gold pieces", gold));
		}
		if (offer.goldPerTurn is int perTurn && perTurn > 0) {
			items.Add(TrFormat("{0} gold per turn", perTurn));
		}
		items.AddRange(offer.techs.Select(t => TrName(t.Name)));
		items.AddRange(offer.resources.Select(r => TrName(r.Name)));
		items.AddRange(offer.cities.Select(c => TrName(c.name)));
		items.AddRange(offer.contacts.Select(p => TrFormat("Contact with {0}", TrName(p.civilization.name))));
		items.AddRange(offer.workers.Select(w => w.GetDisplayName()));
		if (offer.worldMap) {
			items.Add(Tr("World Map"));
		} else if (offer.territoryMap) {
			items.Add(Tr("Territory Map"));
		}
		return items;
	}

	// What the leader says when it brings us a deal of its own.
	public static string Proposal(GameData gameData, Player ai, Player human, TradeOffer aiGives, TradeOffer aiWants) {
		var items = Items(aiWants);
		string get = items.Count == 0 ? null : string.Join(", ", items);
		Func<string, string> extra = word => word switch {
			"GET" => get,
			"GIVE" => string.Join(", ", Items(aiGives)),
			"TECH" => aiGives.techs.Count > 0 ? TrName(aiGives.techs[0].Name) : null,
			"LUXURY" => aiGives.resources.Count > 0 ? TrName(aiGives.resources[0].Name) : null,
			"CIVNAME" => aiGives.contacts.Count > 0 ? TrName(aiGives.contacts[0].civilization.name) : null,
			_ => null,
		};
		string fallback = Tr("\"Let's get down to business...\"");
		if (aiGives.partOfPeaceTreaty || aiWants.partOfPeaceTreaty) {
			return get != null
				? Say("AIGIVEPEACETREATY", ai, human, gameData, fallback, extra: extra)
				: Say("AIPEACETREATY", ai, human, gameData, fallback, extra: extra);
		}
		// In the Russian file the technology barter lines explicitly call
		// the requested item a resource, even when the price is gold.
		if (aiGives.techs.Count > 0 && aiWants.resources.Count > 0) {
			return Say("AITECHTRADE", ai, human, gameData, fallback, extra: extra);
		}
		if (aiGives.resources.Count > 0) {
			return Say("AILUXURYTRADE", ai, human, gameData, fallback, extra: extra);
		}
		if (aiGives.contacts.Count > 0) {
			return Say("AICOMMUNICATIONS", ai, human, gameData, fallback, extra: extra);
		}
		if (aiGives.worldMap || aiGives.territoryMap) {
			return Say("AIMAPTRADE", ai, human, gameData, fallback, extra: extra);
		}
		return Say("AIFIRSTDEAL", ai, human, gameData,
			Tr("I propose a deal that will benefit us both."), extra: extra);
	}

	// The enemy the leader is allied with us against, if any.
	public static Player AllianceEnemy(GameData gameData, Player ai, Player human) {
		if (!PlayerRelationship.TryGetRelationship(ai, human, out PlayerRelationship relationship)) {
			return null;
		}
		MultiTurnDeal alliance = relationship.multiTurnDeals.FirstOrDefault(d => d.dealSubType == DealSubType.MilitaryAlliance);
		return alliance == null ? null : gameData.players.Find(p => p.id == alliance.againstPlayer);
	}
}
