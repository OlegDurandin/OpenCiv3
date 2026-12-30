using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.AI;
using Serilog;

namespace C7GameData;

// Embassies and the diplomatic agreements, per the Civ3 manual (chapter 12)
// and Civilopedia:
//
// - An embassy is set up in a rival's capital for gold, once you know a tech
//   that enables diplomats (Writing) and are at peace with the rival. It is
//   set up once and for good; a war only shuts it until peace. Its cost is
//   distance * size level + 20 + population (CivFanatics, "A Study of
//   Espionage Missions"): the distance from their capital to our nearest
//   city, the level of their capital (1 town, 2 city, 3 metropolis) and its
//   size.
// - Agreements need peace and an embassy on either side, and a tech one of
//   the two knows (per the BIQ: right of passage with Map Making, military
//   alliances with Writing, mutual protection and embargoes with
//   Nationalism). They run for 20 turns, and after that until either side
//   cancels them, which it may then do with no hard feelings; cancelling
//   one sooner breaks it (see Cancel).
//   - Right of passage: each side's units pass freely through the other's
//     territory and use its roads (see Player.CanMoveFreely).
//   - Mutual protection pact: an attack on home soil calls in the partner.
//   - Military alliance against a third civ: both go to war with it. Making
//     a separate peace with it breaks the alliance.
//   - Trade embargo against a third civ: neither side trades luxuries or
//     strategic resources with it.
//   Breaking an agreement (attacking the partner, a separate peace,
//   cancelling it early) is remembered by the victim and by everyone else
//   (see Attitude).
//
// What the AI asks for an agreement, and when it cancels one, is our own
// model.
public static class Treaties {
	private static ILogger log = Log.ForContext(typeof(Treaties));

	public const int EmbassyBaseCost = 20;

	public static bool HasEmbassy(Player owner, Player host) {
		return PlayerRelationship.TryGetRelationship(owner, host, out PlayerRelationship r) && r.hasEmbassy;
	}

	public static bool EitherHasEmbassy(Player a, Player b) => HasEmbassy(a, b) || HasEmbassy(b, a);

	private static City CapitalOf(Player p) {
		return p.cities.Find(c => c.IsCapital()) ?? p.cities.FirstOrDefault();
	}

	// The gold an embassy in the host's capital costs, or null if it has no
	// capital or we have no city.
	public static int? EmbassyCost(Player owner, Player host) {
		City capital = CapitalOf(host);
		if (capital == null || owner.cities.Count == 0) {
			return null;
		}
		int distance = owner.cities.Min(c => c.location.DistanceTo(capital.location));
		return distance * capital.SizeLevel() + EmbassyBaseCost + capital.residents.Count;
	}

	public static bool CanEstablishEmbassy(Player owner, Player host, GameData gameData) {
		if (owner == host || owner.isBarbarians || host.isBarbarians || host.defeated) {
			return false;
		}
		if (!owner.playerRelationships.ContainsKey(host.id) || PlayerRelationship.AtWar(owner, host) || HasEmbassy(owner, host)) {
			return false;
		}
		if (!KnowsTechWith(owner, gameData, t => t.EnablesDiplomats)) {
			return false;
		}
		int? cost = EmbassyCost(owner, host);
		return cost.HasValue && owner.gold >= cost.Value;
	}

	public static void EstablishEmbassy(Player owner, Player host, GameData gameData) {
		if (!CanEstablishEmbassy(owner, host, gameData)) {
			return;
		}
		int cost = EmbassyCost(owner, host).Value;
		owner.gold -= cost;
		owner.playerRelationships[host.id].hasEmbassy = true;
		log.Information($"{owner} established an embassy with {host} for {cost} gold");
	}

	private static bool KnowsTechWith(Player p, GameData gameData, Func<Tech, bool> flag) {
		return gameData.techs.Any(t => flag(t) && p.knownTechs.Contains(t.id));
	}

	private static bool EitherKnows(Player a, Player b, GameData gameData, Func<Tech, bool> flag) {
		return KnowsTechWith(a, gameData, flag) || KnowsTechWith(b, gameData, flag);
	}

	public static bool Has(Player a, Player b, DealSubType type) {
		return PlayerRelationship.TryGetRelationship(a, b, out PlayerRelationship r) && r.multiTurnDeals.Any(d => d.dealSubType == type);
	}

	public static bool AlliedAgainst(Player a, Player b, Player enemy) {
		return PlayerRelationship.TryGetRelationship(a, b, out PlayerRelationship r)
			&& r.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MilitaryAlliance && d.againstPlayer == enemy.id);
	}

	// Whether the player is allied with anyone against the enemy.
	public static bool HasAllianceAgainst(Player p, Player enemy, int? bindingOnTurn = null) {
		return p.playerRelationships.Values.Any(r =>
			r.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MilitaryAlliance && d.againstPlayer == enemy.id
				&& (!bindingOnTurn.HasValue || CancellingBreaksIt(d, bindingOnTurn.Value))));
	}

	// Treat a rival as a military leader only when it clearly outmatches
	// every power we know, including us. Unmet powers don't affect the vote.
	internal static bool MilitaryLeader(GameData game, Player observer, Player enemy) {
		float strength = enemy.CalculateMilitaryStrength();
		if (!observer.playerRelationships.ContainsKey(enemy.id) || strength < 1.5 * observer.CalculateMilitaryStrength()) {
			return false;
		}
		var others = game.GetKnownRivals(observer).Where(p => p != enemy && p.isIncludedInGame).ToList();
		return others.Count > 0 && others.All(p => strength >= 1.5 * p.CalculateMilitaryStrength());
	}

	internal static bool NeedsAlly(GameData game, Player us, Player enemy) {
		if (!HasAllianceAgainst(us, enemy)) {
			return true;
		}
		if (!MilitaryLeader(game, us, enemy)) {
			return false;
		}
		var allies = game.GetKnownRivals(us).Where(p => p.isIncludedInGame && AlliedAgainst(us, p, enemy)
			&& PlayerRelationship.AtWar(p, enemy)).ToList();
		return allies.Count < 2 && us.CalculateMilitaryStrength() + allies.Sum(p => p.CalculateMilitaryStrength())
			< enemy.CalculateMilitaryStrength();
	}

	// Waive the normal fee for a first defensive pact. Each AI evaluates
	// aggression from its own diplomatic history, independently of its partner.
	private static bool NeedsProtection(GameData game, Player us, Player partner) {
		if (!Reputation.TrustedWithCredit(us, partner) || !Reputation.TrustedWithCredit(partner, us) || us.campaign != null
				|| PlayerRelationship.IsInAnyWar(us, game.players) || PlayerRelationship.IsInAnyWar(partner, game.players)
				|| us.playerRelationships.Values.Any(r => r.multiTurnDeals.Any(d => d.dealSubType == DealSubType.MutualProtectionPact)))
			return false;
		foreach (var rival in game.GetKnownRivals(us)) {
			if (rival == partner || !rival.isIncludedInGame) continue;
			var history = us.playerRelationships[rival.id];
			if (history.warDeclarationCount == 0 && history.warDeclarationsWitnessed == 0) continue;
			if (CanThreatenWar(game, us, rival) && CanThreatenWar(game, partner, rival)
					&& MilitaryLeader(game, us, rival))
				return true;
		}
		return false;
	}

	public static bool HasEmbargoAgainst(Player p, Player target) {
		return p.playerRelationships.Values.Any(r =>
			r.multiTurnDeals.Any(d => d.dealSubType == DealSubType.TradeEmbargo && d.againstPlayer == target.id));
	}

	// Whether an embargo keeps the two from trading.
	public static bool Embargoed(Player a, Player b) => HasEmbargoAgainst(a, b) || HasEmbargoAgainst(b, a);

	private static readonly DealSubType[] AgreementTypes = {
		DealSubType.RightOfPassage, DealSubType.MutualProtectionPact, DealSubType.MilitaryAlliance, DealSubType.TradeEmbargo,
	};

	public static bool IsAgreement(MultiTurnDeal deal) => AgreementTypes.Contains(deal.dealSubType);

	// An ultimatum must not bypass a truce, a locked alliance or the
	// promises the AI honors when deciding whether to join a war.
	public static bool CanThreatenWar(GameData game, Player us, Player them) {
		return us != them && !us.defeated && !them.defeated && !us.isBarbarians && !them.isBarbarians
			&& !game.AreInLockedPeace(us, them)
			&& PlayerRelationship.TryGetRelationship(us, them, out var relation) && !relation.AtWar()
			&& BreachesOnWar(us, them, game.turn, false).Count == 0
			&& !relation.multiTurnDeals.Any(d => d.TurnsRemaining(game.turn) > 0);
	}

	// The agreements in force between the two.
	public static List<MultiTurnDeal> AgreementsBetween(Player a, Player b) {
		if (!PlayerRelationship.TryGetRelationship(a, b, out PlayerRelationship r)) {
			return new();
		}
		return r.multiTurnDeals.Where(IsAgreement).ToList();
	}

	// Whether cancelling the agreement now would break it.
	public static bool CancellingBreaksIt(MultiTurnDeal agreement, int currentTurn) {
		return agreement.TurnsRemaining(currentTurn) > 0;
	}

	// Whether the two may cancel their agreements: those a scenario locks in
	// stay.
	public static bool CanCancel(GameData gameData, Player a, Player b) {
		return !gameData.AreInLockedPeace(a, b);
	}

	// A military alliance and the payments or shipments signed with it end
	// together. Never guess which legacy payments (id zero) bought an alliance.
	private static void RemoveAgreement(PlayerRelationship relation, MultiTurnDeal agreement) {
		relation.multiTurnDeals.RemoveAll(d => d.turnStartDeal == agreement.turnStartDeal &&
			((d.dealSubType == agreement.dealSubType && d.againstPlayer == agreement.againstPlayer)
			|| (agreement.dealSubType == DealSubType.MilitaryAlliance && agreement.supplyId != 0 && d.supplyId == agreement.supplyId)));
	}

	// Eliminating the target fulfils the alliance. Neither side broke its word.
	internal static void OnElimination(GameData game, Player target) {
		foreach (var player in game.players) {
			foreach (var relation in player.playerRelationships.Values) {
				foreach (var agreement in relation.multiTurnDeals.FindAll(d => d.againstPlayer == target.id
						&& d.dealSubType is DealSubType.MilitaryAlliance or DealSubType.TradeEmbargo))
					RemoveAgreement(relation, agreement);
			}
		}
		game.InvalidateCachedTradeNetwork();
	}

	// Ends the agreement on both sides. Doing so before its term is up
	// breaks it.
	public static void Cancel(GameData gameData, Player canceller, Player partner, MultiTurnDeal agreement) {
		if (!CanCancel(gameData, canceller, partner) || !IsAgreement(agreement)) return;
		// A repeated cancellation (e.g. from a stale offer) isn't another breach.
		var active = AgreementsBetween(canceller, partner).Find(d => d.dealSubType == agreement.dealSubType
			&& d.againstPlayer == agreement.againstPlayer && d.turnStartDeal == agreement.turnStartDeal);
		if (active != null) EndAgreement(gameData, canceller, partner, active);
	}

	private static void EndAgreement(GameData gameData, Player canceller, Player partner, MultiTurnDeal agreement) {
		bool broken = CancellingBreaksIt(agreement, gameData.turn);
		foreach ((Player from, Player to) in new[] { (canceller, partner), (partner, canceller) }) {
			if (PlayerRelationship.TryGetRelationship(from, to, out PlayerRelationship r)) {
				RemoveAgreement(r, agreement);
			}
		}
		if (broken) {
			Attitude.OnAgreementBroken(canceller, partner, agreement.dealSubType, gameData.players);
			Reputation.OnWordBroken(canceller, $"cancelled its {agreement.dealSubType} with {partner} early", partner);
		}
		if (agreement.dealSubType == DealSubType.TradeEmbargo || agreement.supplyId != 0) {
			gameData.InvalidateCachedTradeNetwork();
		}
		log.Information($"{canceller} cancelled its {agreement.dealSubType} with {partner}{(broken ? " early" : "")}");
	}

	// The offer that would sign the agreement again.
	public static TradeOffer OfferFor(MultiTurnDeal agreement, GameData gameData) {
		Player against = agreement.againstPlayer == null ? null : gameData.players.Find(p => p.id == agreement.againstPlayer && !p.defeated);
		return new TradeOffer {
			rightOfPassage = agreement.dealSubType == DealSubType.RightOfPassage,
			mutualProtection = agreement.dealSubType == DealSubType.MutualProtectionPact,
			allianceAgainst = agreement.dealSubType == DealSubType.MilitaryAlliance ? against : null,
			embargoAgainst = agreement.dealSubType == DealSubType.TradeEmbargo ? against : null,
		};
	}

	// Once their term is up, the AI cancels the agreements it would no
	// longer sign, and returns those it cancelled with each partner.
	public static List<(Player partner, MultiTurnDeal agreement)> ReviewAgreements(Player ai, GameData gameData) {
		List<(Player, MultiTurnDeal)> cancelled = new();
		foreach (Player partner in gameData.players.ToList()) {
			if (partner == ai || !CanCancel(gameData, ai, partner)) {
				continue;
			}
			foreach (MultiTurnDeal agreement in AgreementsBetween(ai, partner)) {
				if (CancellingBreaksIt(agreement, gameData.turn)) {
					continue;
				}
				TradeOffer offer = OfferFor(agreement, gameData);
				bool targetGone = (agreement.dealSubType == DealSubType.MilitaryAlliance || agreement.dealSubType == DealSubType.TradeEmbargo)
					&& offer.allianceAgainst == null && offer.embargoAgainst == null;
				bool warOver = offer.embargoAgainst is Player target && !PlayerRelationship.AtWar(ai, target)
					&& !PlayerRelationship.AtWar(partner, target) && ai.campaign?.Enemy != target.id;
				if (targetGone || warOver || Price(ai, partner, offer, gameData) == null) {
					Cancel(gameData, ai, partner, agreement);
					cancelled.Add((partner, agreement));
				}
			}
		}
		return cancelled;
	}

	// What agreements the two could sign now.
	public class Options {
		public bool rightOfPassage;
		public bool mutualProtection;
		public List<Player> allianceTargets = new();
		public List<Player> embargoTargets = new();

		public bool Any => rightOfPassage || mutualProtection || allianceTargets.Count > 0 || embargoTargets.Count > 0;
	}

	// A campaign can budget the embassy and the agreement together.
	internal static bool PassageUnlocked(GameData game, Player a, Player b) =>
		EitherKnows(a, b, game, t => t.EnablesRightOfPassage) && !Has(a, b, DealSubType.RightOfPassage);

	public static Options Available(GameData gameData, Player a, Player b) {
		Options result = new();
		if (a.isBarbarians || b.isBarbarians || !a.playerRelationships.ContainsKey(b.id) || PlayerRelationship.AtWar(a, b)
			|| !EitherHasEmbassy(a, b)) {
			return result;
		}
		result.rightOfPassage = PassageUnlocked(gameData, a, b);
		result.mutualProtection = EitherKnows(a, b, gameData, t => t.EnablesMutualProtection) && !Has(a, b, DealSubType.MutualProtectionPact);

		List<Player> thirdParties = gameData.players
			.Where(x => x != a && x != b && !x.isBarbarians && !x.defeated && x.isIncludedInGame)
			.Where(x => !gameData.AreInLockedPeace(a, x) && !gameData.AreInLockedPeace(b, x))
			.Where(x => a.playerRelationships.ContainsKey(x.id) && b.playerRelationships.ContainsKey(x.id))
			.ToList();
		if (EitherKnows(a, b, gameData, t => t.EnablesMilitaryAlliances)) {
			result.allianceTargets = thirdParties
				.Where(x => !AlliedAgainst(a, b, x))
				.ToList();
		}
		if (EitherKnows(a, b, gameData, t => t.EnablesTradeEmbargoes)) {
			result.embargoTargets = thirdParties
				.Where(x => !(HasEmbargoAgainst(a, x) && HasEmbargoAgainst(b, x)))
				.ToList();
		}
		return result;
	}

	// The screen mirrors agreements on both sides. Never price one target
	// and then sign against another, or re-sell a commitment already in force.
	internal static bool ValidTerms(GameData game, Player a, Player b, TradeOffer left, TradeOffer right) {
		if (!left.HasAgreements() && !right.HasAgreements()) return true;
		if (left.partOfPeaceTreaty || !PlayerRelationship.TryGetRelationship(a, b, out _)) return false;
		if (left.HasAgreements() && right.HasAgreements() &&
				(left.rightOfPassage != right.rightOfPassage || left.mutualProtection != right.mutualProtection
				|| left.allianceAgainst != right.allianceAgainst || left.embargoAgainst != right.embargoAgainst)) return false;
		var terms = left.HasAgreements() ? left : right;
		if (terms.rightOfPassage && Has(a, b, DealSubType.RightOfPassage)) return false;
		if (terms.mutualProtection && Has(a, b, DealSubType.MutualProtectionPact)) return false;
		bool ValidTarget(Player p) => p != a && p != b && !p.defeated && !p.isBarbarians && p.isIncludedInGame
			&& game.GetPlayer(p.id) == p && !game.AreInLockedPeace(a, p) && !game.AreInLockedPeace(b, p);
		if (terms.allianceAgainst is Player enemy && (!ValidTarget(enemy) || AlliedAgainst(a, b, enemy))) return false;
		if (terms.embargoAgainst is Player target && (!ValidTarget(target)
				|| (HasEmbargoAgainst(a, target) && HasEmbargoAgainst(b, target)))) return false;
		return true;
	}

	// Signs the agreements on the table between a and b.
	public static void Sign(GameData gameData, Player a, Player b, TradeOffer offer, int supplyId = 0) {
		int duration = Trade.DealDuration(gameData);
		MultiTurnDeal Deal(DealType type, DealSubType subType, Player against = null) =>
			new(type, subType, DealDetails.Exchange, 0, null, duration, gameData.turn, against?.id,
				supplyId: subType == DealSubType.MilitaryAlliance ? supplyId : 0);

		if (offer.rightOfPassage) {
			PlayerRelationship.RegisterMultiTurnDeal(a, b, Deal(DealType.DiplomaticAgreement, DealSubType.RightOfPassage));
			gameData.scenarioTrace?.Invoke(a, $"right-of-passage/{b.civilization.name}");
		}
		if (offer.mutualProtection) {
			PlayerRelationship.RegisterMultiTurnDeal(a, b, Deal(DealType.DiplomaticAgreement, DealSubType.MutualProtectionPact));
		}
		if (offer.allianceAgainst is Player enemy) {
			PlayerRelationship.RegisterMultiTurnDeal(a, b, Deal(DealType.Alliance, DealSubType.MilitaryAlliance, enemy));
			gameData.scenarioTrace?.Invoke(a, $"alliance/{b.civilization.name}/{enemy.civilization.name}");
			foreach (Player ally in new[] { a, b }) {
				if (!PlayerRelationship.AtWar(ally, enemy)) {
					// Joining an offensive alliance is voluntary. A staged
					// invasion still breaks passage, unlike a defensive call.
					ally.DeclareWarOn(enemy, gameData.turn);
					new MsgWarDeclarationNotification(ally, enemy).send();
				}
			}
		}
		if (offer.embargoAgainst is Player target) {
			PlayerRelationship.RegisterMultiTurnDeal(a, b, Deal(DealType.Embargo, DealSubType.TradeEmbargo, target));
			EndTradeBetween(a, target, gameData.turn);
			EndTradeBetween(b, target, gameData.turn);
			gameData.InvalidateCachedTradeNetwork();
		}
		log.Information($"{a} and {b} signed: {offer}");
	}

	// Ends the luxury and resource deals between the two, on both sides.
	private static void EndTradeBetween(Player a, Player b, int turn) {
		// Only the signatory chose to cut exports. The embargo target did not.
		if (PlayerRelationship.TryGetRelationship(a, b, out var trade)
				&& trade.multiTurnDeals.Any(d => d.dealDetails == DealDetails.Outbound && d.TurnsRemaining(turn) > 0
					&& d.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn)) {
			Reputation.OnWordBroken(a, $"embargo stopped exports to {b}", b);
		}
		foreach ((Player from, Player to) in new[] { (a, b), (b, a) }) {
			if (PlayerRelationship.TryGetRelationship(from, to, out PlayerRelationship r)) {
				r.multiTurnDeals.RemoveAll(d => d.dealSubType == DealSubType.ResourcePerTurn || d.dealSubType == DealSubType.LuxuryPerTurn
					|| (d.dealSubType == DealSubType.GoldPerTurn && d.paysForResources));
			}
		}
	}

	// Evaluate before war removes the deals. Alliance betrayal and marching
	// in under a right of passage carry distinct penalties (PTW attitude study).
	internal readonly record struct WarBreaches(int Count, int Alliances, bool PassageAbuse) {
		public int VictimPenalty => 4 * Count + 8 * Alliances + (PassageAbuse ? 2 : 0);
		public int WitnessPenalty => Count + Alliances + (PassageAbuse ? 1 : 0);
	}

	internal static WarBreaches BreachesOnWar(Player aggressor, Player defender, int currentTurn, bool sneakAttack) {
		if (!PlayerRelationship.TryGetRelationship(aggressor, defender, out PlayerRelationship r))
			return default;

		var deals = r.multiTurnDeals;
		bool truce = deals.Any(d => d.dealSubType == DealSubType.Peace && d.TurnsRemaining(currentTurn) > 0);
		bool passage = deals.Any(d => d.dealSubType == DealSubType.RightOfPassage && d.TurnsRemaining(currentTurn) > 0);
		int alliances = deals.Count(d => d.dealSubType == DealSubType.MilitaryAlliance && d.TurnsRemaining(currentTurn) > 0);
		// War cancels every bilateral commitment, including promises
		// to embargo a third party. Count only the binding terms.
		int agreements = deals.Count(d => IsAgreement(d) && CancellingBreaksIt(d, currentTurn));
		return new WarBreaches((truce ? 1 : 0) + agreements, alliances, passage && sneakAttack);
	}

	// Campaign planning must count the same reinforcements an invasion
	// will actually call up, even if the aggressor also has a pact.
	internal static bool WouldDefend(Player partner, Player victim, Player aggressor, GameData game) =>
		partner != victim && partner != aggressor && partner.isIncludedInGame
		&& Has(partner, victim, DealSubType.MutualProtectionPact)
		&& PlayerRelationship.TryGetRelationship(partner, aggressor, out var relation) && !relation.AtWar()
		&& !game.AreInLockedPeace(partner, aggressor);

	// A declaration alone cannot trigger a pact (or a chain of pacts).
	// If both sides have one, the first home territory attacked decides.
	// https://forums.civfanatics.com/threads/mutual-protection-pacts-turned-around.672816/
	internal static void OnAttack(Player aggressor, Player victim, Tile tile, GameData gameData) {
		if (gameData == null || victim == null || tile.OwningPlayer() != victim
				|| !PlayerRelationship.TryGetRelationship(aggressor, victim, out var war) || !war.AtWar())
			return;

		foreach (Player partner in gameData.players) {
			if (!WouldDefend(partner, victim, aggressor, gameData))
				continue;
			log.Information($"{partner} honors its pact with {victim} and declares war on {aggressor}");
			partner.DeclareWarOn(aggressor, gameData.turn, honoringTreaty: true);
			new MsgWarDeclarationNotification(partner, aggressor).send();
		}
	}

	// A separate peace with the common enemy breaks military alliances.
	public static void OnPeace(Player left, Player right, GameData gameData) {
		BreakAlliancesAgainst(left, right, gameData);
		BreakAlliancesAgainst(right, left, gameData);
	}

	private static void BreakAlliancesAgainst(Player traitor, Player enemy, GameData gameData) {
		foreach ((ID allyId, PlayerRelationship r) in traitor.playerRelationships) {
			List<MultiTurnDeal> alliances = r.multiTurnDeals
				.Where(d => d.dealSubType == DealSubType.MilitaryAlliance && d.againstPlayer == enemy.id).ToList();
			if (alliances.Count == 0) {
				continue;
			}
			Player ally = gameData.players.Find(p => p.id == allyId);
			foreach (MultiTurnDeal alliance in alliances) {
				if (ally == null) {
					r.multiTurnDeals.Remove(alliance);
				} else {
					// Match both copies after a reload and penalize only an
					// early exit, just as for an explicit cancellation.
					EndAgreement(gameData, traitor, ally, alliance);
				}
			}
		}
	}

	// What the AI asks, in gold, for signing the agreements in the offer
	// with the other civ, or null if it won't sign them at all.
	public static int? Price(Player ai, Player other, TradeOffer offer, GameData gameData) {
		int k = 100 * (Math.Max(0, ai.EraIndex()) + 1);
		Attitude.Band towardsThem = Attitude.Of(ai, other, gameData);
		bool friendly = towardsThem == Attitude.Band.Polite || towardsThem == Attitude.Band.Gracious;
		bool hostile = towardsThem == Attitude.Band.Annoyed || towardsThem == Attitude.Band.Furious;
		int price = 0;

		// Apply the same trust check to negotiated military commitments
		// as to AI recruitment, including offers sweetened with cash.
		if ((offer.mutualProtection || offer.allianceAgainst != null)
				&& (!Reputation.TrustedWithCredit(other, ai) || Reputation.KnowsBrokenAlliance(ai, other, gameData)))
			return null;

		if (offer.rightOfPassage) {
			if (hostile || Reputation.KnowsPassageAbuse(ai, other, gameData)) {
				return null;
			}
			price += friendly ? 0 : k / 2;
		}

		if (offer.mutualProtection) {
			if (!friendly) {
				return null;
			}
			price += towardsThem == Attitude.Band.Gracious || NeedsProtection(gameData, ai, other) ? 0 : k;
		}

		if (offer.allianceAgainst is Player enemy) {
			// It joins a war only against someone it likes less, and only if
			// it isn't badly outmatched.
			if (hostile || Attitude.Points(ai, enemy, gameData) <= Attitude.Points(ai, other, gameData)) {
				return null;
			}
			if (!PlayerRelationship.AtWar(ai, enemy)) {
				// Avoid breaking a truce or a live contract by joining.
				if (!CanThreatenWar(gameData, ai, enemy)) {
					return null;
				}
				double strength = ai.CalculateMilitaryStrength();
				double opposition = enemy.CalculateMilitaryStrength();
				bool counterweight = PlayerRelationship.AtWar(other, enemy) && MilitaryLeader(gameData, ai, enemy)
					&& strength >= 0.25 * opposition && strength + other.CalculateMilitaryStrength() >= 0.75 * opposition;
				if (strength < opposition / 2 && !counterweight) {
					return null;
				}
				price += Attitude.Of(ai, enemy, gameData) == Attitude.Band.Furious ? 0 : counterweight ? k / 2 : k;
			}
		}

		if (offer.embargoAgainst is Player target) {
			if (gameData.AreInLockedPeace(ai, target) || Coalition.SameSide(gameData, ai, target))
				return null;
			Attitude.Band towardsTarget = Attitude.Of(ai, target, gameData);
			if (towardsTarget == Attitude.Band.Polite || towardsTarget == Attitude.Band.Gracious) {
				return null;
			}
			// A blockade must not cripple our own production. Ask to be
			// compensated for trade income sacrificed by the embargo.
			if (EconomicAI.ReliesOnSupplier(gameData, ai, target)) return null;
			if (PlayerRelationship.TryGetRelationship(ai, target, out var trade)) {
				price += trade.multiTurnDeals.Where(d => d.paysForResources && d.dealDetails == DealDetails.Inbound)
					.Sum(d => d.goldPerTurn * d.TurnsRemaining(gameData.turn));
			}
			price += towardsTarget == Attitude.Band.Cautious ? k / 2 : 0;
		}

		return price;
	}
}
