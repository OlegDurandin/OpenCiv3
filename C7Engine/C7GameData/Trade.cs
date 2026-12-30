using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7Engine.Pathing;
using Serilog;

namespace C7GameData;

// What civilizations can trade besides gold and techs, per the Civ3 manual
// (chapter 12) and Civilopedia:
//
// - Gold per turn, paid for the length of a deal (20 turns) unless war
//   breaks out.
// - Luxuries and strategic resources, for the length of a deal, when a trade
//   route joins the two capitals. Only a surplus can be sold: one source
//   supplies the whole civilization. A bought resource reaches the cities
//   connected to the buyer's capital.
// - The world map (everything the giver knows) or the territory map (its
//   borders), once both know a tech that enables map trading (Navigation).
// - Contact with civilizations the receiver hasn't met, once both know a tech
//   that enables communication trading (Printing Press).
//
// Civ3 shows a territory map as bare outlines; we reveal the squares inside
// the borders. Base prices are in TradeValuation.cs.
public static partial class Trade {
	private static ILogger log = Log.ForContext(typeof(Trade));

	public static int DealDuration(GameData gameData) {
		int duration = gameData.rules?.DefaultDealDuration ?? 0;
		return duration > 0 ? duration : 20;
	}

	// Conquests 0x440f60 values 1 gold per turn at 18 gold for a
	// 20-turn contract. Scale that discount for custom OpenCiv3 terms.
	// The actual transfers still run for the entire contract.
	internal static int InstallmentValue(GameData game) => Math.Max(1, (int)(DealDuration(game) * 9L / 10));

	// Evaluate against knowledge before the deal. A bundle cannot supply
	// its own prerequisites or skip the recipient into a later era.
	public static bool CanTransferTech(Player giver, Player receiver, Tech tech) =>
		!tech.CannotBeTraded && giver.knownTechs.Contains(tech.id) && !receiver.HasTech(tech.id)
		&& EraUtils.GetEraIndex(tech.EraCivilopediaName) <= receiver.EraIndex()
		&& tech.Prerequisites.All(required => receiver.HasTech(required.id));

	// Quotes can replace the cash on the table. Acceptance and settlement
	// must also check both treasuries before changing either one.
	internal static bool CanSettleGold(Player a, TradeOffer fromA, Player b, TradeOffer fromB) {
		long left = fromA.gold ?? 0, right = fromB.gold ?? 0;
		return left >= 0 && right >= 0 && left <= a.gold && right <= b.gold
			&& a.gold - left + right <= int.MaxValue && b.gold - right + left <= int.MaxValue;
	}

	// Recheck pending proposals against the current game before valuing or
	// transferring them. Each item can only be handed over once.
	internal static bool ValidDraft(GameData game, Player a, TradeOffer fromA, Player b, TradeOffer fromB) {
		if (a == b || a.defeated || b.defeated || a.isBarbarians || b.isBarbarians
				|| !a.isIncludedInGame || !b.isIncludedInGame || fromA.partOfPeaceTreaty != fromB.partOfPeaceTreaty
				|| !PlayerRelationship.TryGetRelationship(a, b, out _) || !PlayerRelationship.TryGetRelationship(b, a, out _)
				|| fromA.partOfPeaceTreaty != PlayerRelationship.AtWar(a, b)
				|| (fromA.partOfPeaceTreaty && game.AreInLockedWar(a, b))) return false;
		if (!Treaties.ValidTerms(game, a, b, fromA, fromB)) return false;
		return ValidItems(game, a, b, fromA) && ValidItems(game, b, a, fromB);
	}

	private static bool ValidItems(GameData game, Player giver, Player receiver, TradeOffer offer) {
		if (offer.gold < 0 || offer.goldPerTurn < 0) return false;
		if (offer.resources.Count > 0 && (offer.resources.Any(r => string.IsNullOrEmpty(r?.Key))
				|| offer.resources.Select(r => r.Key).Distinct().Count() != offer.resources.Count
				|| Treaties.Embargoed(giver, receiver))) return false;
		// A quote can outlive the road, the seller's surplus or the buyer's
		// shortage. Recheck at execution too, before taking any payment.
		// Wartime routes can reopen as part of signing a peace treaty.
		if (offer.resources.Count > 0 && !offer.partOfPeaceTreaty
				&& !offer.resources.All(ResourcesFor(game, giver, receiver).Remove)) return false;
		if (offer.techs.Count > 0 && (!offer.techs.All(t => t != null && game.GetTech(t.id) == t
				&& CanTransferTech(giver, receiver, t))
				|| offer.techs.Select(t => t.id).Distinct().Count() != offer.techs.Count)) return false;
		if (offer.worldMap && (offer.territoryMap || !CanGiveWorldMap(giver, receiver))) return false;
		if (offer.territoryMap && !CanGiveTerritoryMap(giver, receiver)) return false;
		if (offer.contacts.Count > 0 && !offer.contacts.All(ContactsFor(game, giver, receiver).Remove)) return false;
		if (offer.cities.Count > 0 && !offer.cities.All(CitiesFor(giver).Remove)) return false;
		if (offer.workers.Count > 0 && !offer.workers.All(WorkersFor(giver).Remove)) return false;
		return true;
	}

	public static bool CanTradeMaps(Player p) => KnowsTechWith(p, t => t.EnablesMapTrading);

	public static bool CanTradeCommunications(Player p) => KnowsTechWith(p, t => t.EnablesCommunicationTrading);

	private static bool KnowsTechWith(Player p, Func<Tech, bool> flag) {
		List<Tech> techs = EngineStorage.gameData?.techs ?? new();
		return techs.Any(t => flag(t) && p.knownTechs.Contains(t.id));
	}

	// The most gold per turn the giver can promise: what it earns now.
	public static int MaxGoldPerTurn(Player giver) {
		return giver.cities.Count == 0 ? 0 : Math.Max(0, giver.CalculateGoldPerTurn());
	}

	// The luxuries and strategic resources the giver could supply the
	// receiver: ones it has a surplus of and the receiver lacks and knows of.
	public static List<Resource> ResourcesFor(GameData gameData, Player giver, Player receiver) {
		TradeNetwork network = gameData.GetTradeNetwork();
		if (Treaties.Embargoed(giver, receiver) || !network.CapitalsConnected(giver, receiver)) {
			return new();
		}
		return gameData.Resources
			.Where(r => r.Category == ResourceCategory.LUXURY || r.Category == ResourceCategory.STRATEGIC)
			.Where(r => giver.KnowsAboutResource(r) && receiver.KnowsAboutResource(r))
			.Where(r => network.SurplusOf(giver, r) > 0 && !network.CapitalHasAccess(receiver, r))
			.ToList();
	}

	public static bool CanGiveWorldMap(Player giver, Player receiver) {
		return CanTradeMaps(giver) && CanTradeMaps(receiver)
			&& giver.tileKnowledge.knownTiles.Any(t => !receiver.tileKnowledge.isTileKnown(t));
	}

	public static bool CanGiveTerritoryMap(Player giver, Player receiver) {
		return CanTradeMaps(giver) && CanTradeMaps(receiver)
			&& TerritoryOf(giver).Any(t => !receiver.tileKnowledge.isTileKnown(t));
	}

	private static IEnumerable<Tile> TerritoryOf(Player p) {
		return p.tileKnowledge.knownTiles.Where(t => t.OwningPlayer() == p);
	}

	// The civilizations the giver could introduce the receiver to.
	public static List<Player> ContactsFor(GameData gameData, Player giver, Player receiver) {
		if (!CanTradeCommunications(giver) || !CanTradeCommunications(receiver)) {
			return new();
		}
		return gameData.players
			.Where(p => p != giver && p != receiver && !p.isBarbarians && !p.defeated && p.isIncludedInGame)
			.Where(p => giver.playerRelationships.ContainsKey(p.id) && !receiver.playerRelationships.ContainsKey(p.id))
			.ToList();
	}

	// The cities the giver could hand over: any but its capital. The Civ3
	// manual: "under normal circumstances a leader would rather go to war
	// than trade one away", so an AI gives one up only to make peace (see
	// Player.WouldAcceptDealFrom).
	public static List<City> CitiesFor(Player giver) {
		return giver.cities.Where(c => !c.IsCapital()).ToList();
	}

	// Our value of a city: 50 gold a citizen in the ancient times, 100 in
	// the middle ages and so on, and 2 gold a shield its buildings cost.
	public static int CityValue(City city, Player p) {
		int buildings = city.constructed_buildings.Sum(b => b.building.shieldCost);
		return 50 * city.residents.Count * EraFactor(p) + 2 * buildings;
	}

	// The workers the giver could hand over: the Civ3 manual, "Any Worker
	// currently in your capital city can be offered for trade ... A traded
	// Worker retains its nationality, just like a captured one."
	public static List<MapUnit> WorkersFor(Player giver) {
		City capital = giver.cities.Find(c => c.IsCapital());
		if (capital == null) {
			return new();
		}
		return capital.location.unitsOnTile
			.Where(u => u.owner == giver && u.unitType.isWorker && !u.IsLoaded() && !u.IsInArmy())
			.ToList();
	}

	// Our value of a worker: 3 gold a shield it costs.
	public static int WorkerValue(MapUnit worker) => 3 * worker.unitType.shieldCost;

	// Carries out what the giver promised the receiver, besides gold and techs.
	public static void Give(GameData gameData, Player giver, Player receiver, TradeOffer offer, bool paysForResources = false,
			int supplyId = 0, bool alliance = false) {
		int duration = DealDuration(gameData);
		if (offer.goldPerTurn is int gpt && gpt > 0) {
			PlayerRelationship.RegisterMultiTurnDeal(giver, receiver, new MultiTurnDeal(DealType.Gold, DealSubType.GoldPerTurn,
				DealDetails.Outbound, gpt, null, duration, gameData.turn, paysForResources: paysForResources,
				supplyId: paysForResources || alliance ? supplyId : 0));
		}

		foreach (Resource r in offer.resources) {
			bool luxury = r.Category == ResourceCategory.LUXURY;
			PlayerRelationship.RegisterMultiTurnDeal(giver, receiver, new MultiTurnDeal(
				luxury ? DealType.Luxury : DealType.Resource,
				luxury ? DealSubType.LuxuryPerTurn : DealSubType.ResourcePerTurn,
				DealDetails.Outbound, 0, r.Key, duration, gameData.turn, supplyId: supplyId));
		}
		if (offer.resources.Count > 0) {
			gameData.InvalidateCachedTradeNetwork();
		}

		if (offer.worldMap) {
			ShareMap(giver, receiver, giver.tileKnowledge.knownTiles.ToList());
		} else if (offer.territoryMap) {
			ShareMap(giver, receiver, TerritoryOf(giver).ToList());
		}

		foreach (Player contact in offer.contacts) {
			receiver.EnsureRelationshipExists(contact);
		}

		foreach (City city in offer.cities.Where(c => c.owner == giver && !c.IsCapital()).ToList()) {
			CityInteractions.TradeCity(city, receiver);
		}

		// A worker goes to the receiver's capital (our choice).
		City receiverCapital = receiver.cities.Find(c => c.IsCapital()) ?? receiver.cities.FirstOrDefault();
		foreach (MapUnit worker in offer.workers.Where(w => w.owner == giver && gameData.mapUnits.Contains(w)).ToList()) {
			worker.ChangeOwner(receiver);
			if (receiverCapital != null) {
				Trespass.MoveTo(worker, receiverCapital.location);
			}
		}

		if (!offer.IsEmpty()) {
			log.Information($"{giver} gives {receiver} {offer}");
		}
	}

	private static void ShareMap(Player giver, Player receiver, List<Tile> tiles) {
		receiver.tileKnowledge.LearnTilesFrom(giver.tileKnowledge, tiles);
	}

	public static int ContactValue(Player p) => 40 * EraFactor(p);

	private static int EraFactor(Player p) => Math.Max(0, p.EraIndex()) + 1;

	// A temporary interruption can be repaired until settlement. If still
	// blocked, end the exchange before either treasury is charged. Losing
	// a route alone does not identify which nation, if any, broke its word.
	internal static void EndInterruptedSupplies(GameData game) {
		var network = game.GetTradeNetwork();
		if (network.Interrupted.Count == 0) return;
		foreach (var (player, partner, shipment) in network.Interrupted) {
			EndSupply(player, partner, shipment);
		}
		game.InvalidateCachedTradeNetwork();
	}

	private static void EndSupply(Player player, Player partner, MultiTurnDeal shipment) {
		foreach (var (side, other) in new[] { (player, partner), (partner, player) }) {
			if (!side.playerRelationships.TryGetValue(other.id, out var relation)) continue;
			var ended = relation.multiTurnDeals.FindAll(d => d.supplyId == shipment.supplyId
				&& d.turnStartDeal == shipment.turnStartDeal
				&& (d.paysForResources || d.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn));
			foreach (var item in ended) relation.multiTurnDeals.Remove(item);
			if (side.isHuman && ended.Count > 0)
				new MsgDealsEnded(side, other, ended).send();
		}
	}

	// Civ3's preference "Always renegotiate deals", on by default. Players
	// say that without it a deal keeps running until someone reopens it
	// (CivFanatics 114518). Ours: it runs for whole terms, only if goods or
	// gold go both ways each turn, as nothing would pay for another term of a
	// sale for a lump sum; and a furious AI lets it end.
	private static void ExtendDeals(GameData gameData) {
		if (C7Settings.GetBoolOrDefault(C7Settings.Orders.SectionName, C7Settings.Orders.RenegotiateDeals, true)) return;
		foreach (Player human in gameData.players.Where(p => p.isHuman && !p.defeated)) {
			foreach ((ID otherId, PlayerRelationship ours) in human.playerRelationships) {
				Player ai = gameData.players.Find(p => p.id == otherId);
				if (ai == null || ai.isHuman || ai.defeated || ours.AtWar()
						|| !ai.playerRelationships.TryGetValue(human.id, out var theirs)
						|| Attitude.Of(ai, human, gameData) == Attitude.Band.Furious) {
					continue;
				}
				bool Ended(MultiTurnDeal d) => d.supplyId != 0 && !Treaties.IsAgreement(d) && d.dealSubType != DealSubType.Peace
					&& d.TurnsRemaining(gameData.turn) <= 0;
				foreach (var shipment in ours.multiTurnDeals.Where(Ended).GroupBy(d => (d.supplyId, d.turnStartDeal)).ToList()) {
					if (shipment.Select(d => d.dealDetails).Distinct().Count() < 2) continue;
					foreach (MultiTurnDeal deal in shipment.Concat(theirs.multiTurnDeals.Where(d => Ended(d)
							&& (d.supplyId, d.turnStartDeal) == shipment.Key)).ToList()) {
						deal.Extend(gameData.turn);
					}
				}
			}
		}
	}

	// Ends deals that have run their course, on both sides.
	public static void ExpireDeals(GameData gameData) {
		ExtendDeals(gameData);
		bool resourcesChanged = false;
		foreach (Player player in gameData.players) {
			foreach ((ID otherId, PlayerRelationship relationship) in player.playerRelationships) {
				Player other = gameData.players.Find(p => p.id == otherId);
				// A locked alliance fixes diplomatic relations, not the term of a shipment.
				if (other == null || relationship.AtWar()) {
					continue;
				}
				// Peace doesn't expire on its own, and agreements run until
				// cancelled (see Treaties).
				List<MultiTurnDeal> ended = relationship.multiTurnDeals
					.Where(d => d.dealSubType != DealSubType.Peace && !Treaties.IsAgreement(d) && d.TurnsRemaining(gameData.turn) <= 0)
					.ToList();
				if (player.isHuman && ended.Count > 0) {
					new MsgDealsEnded(player, other, ended).send();
				}
				foreach (MultiTurnDeal deal in ended) {
					relationship.multiTurnDeals.Remove(deal);
					if (!player.isHuman && other.isHuman) {
						relationship.dealsToRenew.Add(deal);
					}
					resourcesChanged |= deal.dealSubType == DealSubType.ResourcePerTurn || deal.dealSubType == DealSubType.LuxuryPerTurn;
					log.Information($"Deal {deal.dealSubType} between {player} and {other} has ended");
				}
			}
		}
		if (resourcesChanged) {
			gameData.InvalidateCachedTradeNetwork();
		}
	}

	// Review each shipment separately. The AI checks the route, price and
	// credit again when it actually opens talks, including after a reload.
	public static (TradeOffer aiWants, TradeOffer aiGives)? RenewalFor(GameData gameData, Player ai, Player human) {
		if (!PlayerRelationship.TryGetRelationship(ai, human, out var relationship)) return null;
		var pending = relationship.dealsToRenew;
		if (pending.Count == 0) return null;
		if (relationship.AtWar() || ai.defeated || human.defeated || Attitude.Of(ai, human, gameData) == Attitude.Band.Furious) {
			pending.Clear();
			return null;
		}
		if (relationship.lastRenewalTurn == gameData.turn) return null;

		// Old saves lack shipment identifiers. Review their resources together
		// by start turn, but never roll an unrelated installment into a renewal.
		pending.RemoveAll(d => d.dealSubType == DealSubType.GoldPerTurn && (!d.paysForResources || d.supplyId == 0));
		while (pending.Count > 0) {
			var first = pending[0];
			bool SameShipment(MultiTurnDeal d) => d.supplyId == first.supplyId && d.turnStartDeal == first.turnStartDeal;
			var ended = pending.FindAll(SameShipment);
			pending.RemoveAll(SameShipment);
			var offer = ReviewShipment(gameData, ai, human, ended);
			if (offer == null) continue;
			relationship.lastRenewalTurn = gameData.turn;
			return offer;
		}
		return null;
	}

	private static (TradeOffer aiWants, TradeOffer aiGives)? ReviewShipment(GameData gameData, Player ai,
			Player human, List<MultiTurnDeal> ended) {
		TradeOffer aiGives = new();
		TradeOffer aiWants = new();
		List<Resource> canGive = ResourcesFor(gameData, ai, human);
		List<Resource> canGet = ResourcesFor(gameData, human, ai);
		foreach (MultiTurnDeal deal in ended) {
			bool aiGave = deal.dealDetails == DealDetails.Outbound;
			TradeOffer side = aiGave ? aiGives : aiWants;
			if (deal.dealSubType == DealSubType.GoldPerTurn) {
				side.goldPerTurn = (side.goldPerTurn ?? 0) + deal.goldPerTurn;
				continue;
			}
			Resource resource = gameData.Resources.Find(r => r.Key == deal.resourcePerTurn);
			// Don't quote the old price for only a fraction of a shipment.
			if (resource == null || !(aiGave ? canGive : canGet).Remove(resource)) return null;
			side.resources.Add(resource);
		}
		if (aiGives.goldPerTurn > MaxGoldPerTurn(ai)) {
			aiGives.goldPerTurn = null;
		}
		if (aiWants.goldPerTurn > MaxGoldPerTurn(human)) {
			aiWants.goldPerTurn = null;
		}
		if (aiGives.resources.Count == 0 && aiWants.resources.Count == 0) return null;
		if (!aiGives.IsEmpty() && !aiWants.IsEmpty() && ai.WouldAcceptDealFrom(gameData, human, aiWants, aiGives))
			return (aiWants, aiGives);

		// Only the buyer's payment may change. In particular, when the AI
		// bought a human export for cash, it must make a fresh bid for it.
		if (aiGives.resources.Count == 0)
			aiGives = Negotiation.WhatWillYouGive(gameData, ai, human, aiWants);
		else if (aiWants.resources.Count == 0)
			aiWants = Negotiation.WhatDoYouWant(gameData, ai, human, aiGives);
		else
			return null;
		return aiGives != null && aiWants != null && !aiGives.IsEmpty() && !aiWants.IsEmpty()
			&& ai.WouldAcceptDealFrom(gameData, human, aiWants, aiGives) ? (aiWants, aiGives) : null;
	}

	// A civ that can't pay what it promised stops paying.
	public static HashSet<Player> CancelGoldPerTurnDealsOf(Player payer, GameData gameData) {
		var recipients = new HashSet<Player>();
		foreach ((ID otherId, PlayerRelationship relationship) in payer.playerRelationships) {
			Player other = gameData.players.Find(p => p.id == otherId);
			foreach (MultiTurnDeal deal in relationship.multiTurnDeals
				.Where(d => d.dealSubType == DealSubType.GoldPerTurn && d.dealDetails == DealDetails.Outbound).ToList()) {
				if (other != null) recipients.Add(other);
				if (other != null && deal.paysForResources && deal.supplyId != 0) {
					EndSupply(payer, other, deal);
					gameData.InvalidateCachedTradeNetwork();
				} else if (relationship.multiTurnDeals.Remove(deal) && other != null
						&& other.playerRelationships.TryGetValue(payer.id, out PlayerRelationship theirs)) {
					MultiTurnDeal counterpart = theirs.multiTurnDeals.FirstOrDefault(d => d.dealSubType == DealSubType.GoldPerTurn
						&& d.dealDetails == DealDetails.Inbound && d.goldPerTurn == deal.goldPerTurn
						&& d.paysForResources == deal.paysForResources && d.supplyId == deal.supplyId && d.turnStartDeal == deal.turnStartDeal);
					theirs.multiTurnDeals.Remove(counterpart);
				}
				log.Information($"{payer} can't pay {other} {deal.goldPerTurn} gold per turn any more");
				Reputation.OnWordBroken(payer, $"stopped paying {other}", other);
			}
		}
		return recipients;
	}
}
