using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.AIData;
using C7GameData.Save;
using C7Engine.AI;
using C7Engine.AI.StrategicAI;
using C7Engine.AI.UnitAI;
using Serilog;
using System.Diagnostics;
using static C7GameData.PlayerRelationship;

namespace C7Engine {
	public class PlayerAI {
		private static ILogger log = Log.ForContext<PlayerAI>();

		public static readonly int MAX_LAND_EXPLORERS = 10;
		public static readonly int MAX_WATER_EXPLORERS = 4;
		internal const int MAX_AI_LUXURY_SLIDER = 5;

		public static async Task PlayTurn(Player player, GameData gameData) {
			if (player.isHuman || player.isBarbarians || !player.isIncludedInGame) {
				return;
			}
			DomesticAI.FinishRevolution(player, gameData);
			DomesticAI.ConsiderMobilization(player, gameData);

			Stopwatch stopwatch = new Stopwatch();
			stopwatch.Start();
			log.Information("-> Begin " + player.civilization.cityNames[0] + " turn");

			// Deals that have run their course end at the end of the turn, see
			// Trade.ExpireDeals.
			MaybeMakePeaceWithOtherAIs(player, gameData);
			await MaybeOfferPeaceToHumans(player, gameData);
			GarrisonAI.ExpediteDefense(player, gameData);
			MaybeEstablishEmbassy(player, gameData);
			MaybeRunEspionage(player, gameData);
			foreach ((Player partner, MultiTurnDeal agreement) in Treaties.ReviewAgreements(player, gameData)) {
				if (partner.isHuman) {
					new MsgAgreementCancelled(player, partner, Treaties.OfferFor(agreement, gameData)).send();
				}
			}
			await MaybeOfferRenewals(player, gameData);
			if (GameData.rng.Next(8) == 0) {
				await MaybeDemandTribute(player, gameData);
			}
			if (GameData.rng.Next(100) < 10) {
				await MaybeProposeToHumans(player, gameData);
			}
			await MaybeAskTrespassersToLeave(player, gameData);
			MaybeDraft(player, gameData);
			if (GameData.rng.Next(100) < 20) {
				MaybeRecruitAllies(player, gameData);
			}
			if (GameData.rng.Next(100) < 20) {
				MaybeMakeAgreementWithAIs(player, gameData);
			}
			CampaignAI.OnTurn(player, gameData);
			MaybeDoPriorityReevaluation(player);
			MaybePickTechToResearch(player, gameData.techs);

			// Roughly every 4 turns, see if there are trades to be made.
			if (GameData.rng.Next(100) < 25) {
				await AttemptTrading(player);
				AttemptResourceTrades(player, gameData);
				KnowledgeTradeAI.TradeWithAIs(player, gameData);
			}

			VictoryPlan.Evaluate(player, gameData).ScheduleLaunch(player, gameData);
			NavalWarAI.ExpediteCarrier(player, gameData);
			MaybeUpgradeUnits(player, gameData);
			var retiredGun = DomesticAI.SurplusSiegeGun(player, gameData);
			if (retiredGun != null)
				await gameData.DisbandUnit(retiredGun);
			var assigned = await DoUnitActions(player);
			SettlementAI.ReviewOrders(player);
			ScenarioAI.ReviewTreasureOrders(player, gameData);
			PillageEnemySquares(player);

			// Before ending the turn, adjust our sliders. We do this after unit
			// moves so that any worker moves that finished during the unit moves
			// will be usable (like if a luxury got hooked up).
			int reserve = DomesticAI.ConsiderRevolution(player, gameData, out var stocking);
			AdjustSliders(player, reserve, stocking);
			foreach (var city in player.cities) {
				if (NavalWarAI.ExpediteHarbor(city, gameData, reserve))
					gameData.scenarioTrace?.Invoke(player, "fishing-harbor");
				else if (DomesticAI.ExpediteOrderBuilding(city, gameData, reserve))
					gameData.scenarioTrace?.Invoke(player, "harvest-building");
				else continue;
				break;
			}
			// If the last city still cannot pay, check once more for an idle
			// unit after movement and the final budget adjustments.
			if ((retiredGun == null || (player.cities.Count == 1 && player.gold + player.CalculateGoldPerTurn() < 0))
					&& (DomesticAI.SurplusWorker(player) ?? DomesticAI.SurplusGarrison(player, gameData)
					?? DomesticAI.IdleScout(player, gameData, assigned)
					?? DomesticAI.SurplusDetachment(player, gameData, assigned)
					?? DomesticAI.SurplusTransport(player, gameData, assigned)
					?? DomesticAI.SurplusReserve(player, gameData, assigned)) is MapUnit surplus) {
				await gameData.DisbandUnit(surplus);
				DomesticAI.SetResearchBudget(player, gameData, reserve);
			}

			log.Information("-> End " + player.civilization.cityNames[0] + $" turn {stopwatch.ElapsedMilliseconds} milliseconds");
		}

		// AIs at war make peace once both are willing to talk and agree on
		// the price and a payment schedule they can afford.
		public static void MaybeMakePeaceWithOtherAIs(Player us, GameData gameData) {
			if (us.isHuman) return;
			foreach (Player them in gameData.players) {
				if (them == us || them.isHuman || them.isBarbarians || them.defeated || !them.isIncludedInGame) {
					continue;
				}
				if (!us.playerRelationships.ContainsKey(them.id) || !AtWar(us, them)) {
					continue;
				}
				if (!PeaceTalks.MayPropose(us, them, gameData)) {
					continue;
				}

				int? ourPrice = PeaceTalks.Price(us, them, gameData);
				int? theirPrice = PeaceTalks.Price(them, us, gameData);
				if (!ourPrice.HasValue || !theirPrice.HasValue || ourPrice.Value + theirPrice.Value > 0) {
					continue;
				}
				var wePay = PeaceTalks.Payment(us, them, theirPrice.Value, gameData);
				var theyPay = PeaceTalks.Payment(them, us, ourPrice.Value, gameData);
				if (wePay == null || theyPay == null) {
					continue;
				}
				us.ExecuteDeal(gameData, them, theyPay, wePay);

				// Our war priorities are no longer valid.
				us.turnsUntilPriorityReevaluation = 0;
				them.turnsUntilPriorityReevaluation = 0;
			}
		}

		// How often an AI may offer a human peace.
		public const int TURNS_BETWEEN_PEACE_OFFERS = 10;

		// The peace an AI at war with a human would offer this turn, if any:
		// it asks for what it wants (when the human can pay), or offers what
		// it would pay.
		public static (TradeOffer aiWants, TradeOffer aiGives)? PeaceOfferFor(Player us, Player human, GameData gameData) {
			if (!PlayerRelationship.TryGetRelationship(us, human, out PlayerRelationship relationship) || !relationship.AtWar()) {
				return null;
			}
			if (!PeaceTalks.MayPropose(us, human, gameData)) {
				return null;
			}
			if (relationship.lastPeaceProposalTurn >= 0
				&& gameData.turn - relationship.lastPeaceProposalTurn < TURNS_BETWEEN_PEACE_OFFERS) {
				return null;
			}

			int? price = PeaceTalks.Price(us, human, gameData);
			if (!price.HasValue) {
				return null;
			}

			var aiWants = PeaceTalks.Payment(human, us, price.Value, gameData);
			var aiGives = PeaceTalks.Payment(us, human, -price.Value, gameData);
			if (aiWants == null) {
				aiWants = new TradeOffer { partOfPeaceTreaty = true };
				// Short of gold, the human pays with the city nearest to us
				// that makes up the difference (our model of Civ3's AI asking
				// for cities to end a war it is winning).
				City city = CityToDemand(us, human, price.Value - human.gold);
				if (city == null) {
					return null;
				}
				aiWants.cities.Add(city);
				int rest = price.Value - Trade.CityValue(city, us);
				if (rest > 0) {
					aiWants.gold = rest;
				}
			} else if (aiGives == null) {
				aiGives = new TradeOffer { partOfPeaceTreaty = true, gold = us.gold > 0 ? us.gold : null };
			}
			return (aiWants, aiGives);
		}

		// The victim's city nearest to our cities worth at least the given
		// value, or null.
		public static City CityToDemand(Player us, Player victim, int value) {
			return Trade.CitiesFor(victim)
				.Where(c => Trade.CityValue(c, us) >= value)
				.OrderBy(c => us.cities.Count == 0 ? 0 : us.cities.Min(o => o.location.DistanceTo(c.location)))
				.FirstOrDefault();
		}

		private static async Task MaybeOfferPeaceToHumans(Player us, GameData gameData) {
			foreach (Player human in gameData.players.Where(p => p.isHuman && !p.defeated).ToList()) {
				var offer = PeaceOfferFor(us, human, gameData);
				if (offer == null) {
					continue;
				}
				us.playerRelationships[human.id].lastPeaceProposalTurn = gameData.turn;
				log.Information($"{us} offers {human} peace: wants {offer.Value.aiWants.ToString()}, gives {offer.Value.aiGives.ToString()}");
				new MsgShowTradeOffer(us, human, offer.Value.aiWants, offer.Value.aiGives).send();
				await EngineStorage.WaitForMessageToEngine<MsgDiplomacyCompleted>();
			}
		}

		// How often an AI may propose a human an agreement or a trade.
		public const int TURNS_BETWEEN_PROPOSALS = 10;

		private static bool ProposedRecently(PlayerRelationship relationship, int turn) {
			return relationship.lastProposalTurn >= 0 && turn - relationship.lastProposalTurn < TURNS_BETWEEN_PROPOSALS;
		}

		// New voluntary proposals share a cooldown. Peace talks, demands and
		// renewal of an expiring contract have their own timing.
		private static async Task ProposeToHuman(Player us, Player human, GameData gameData, TradeOffer want, TradeOffer give) {
			PlayerRelationship relationship = us.playerRelationships[human.id];
			string techTrade = null;
			if (want.techs.Count > 0 || give.techs.Count > 0) {
				// Snapshot before the player can edit the offer. Other leaders may
				// still propose different technologies or a different price.
				static string Terms(TradeOffer side) =>
					$"{side.gold ?? 0}:{string.Join(",", side.techs.Select(t => t.id.ToString()).Order(StringComparer.Ordinal))}";
				techTrade = $"{Terms(want)}|{Terms(give)}";
				if (gameData.players.Any(p => p.playerRelationships.TryGetValue(human.id, out var previous)
						&& ProposedRecently(previous, gameData.turn) && previous.lastDeclinedTechTrade == techTrade)) {
					return;
				}
			}

			relationship.lastProposalTurn = gameData.turn;
			relationship.lastDeclinedTechTrade = null;
			// A previous deal this turn also sets lastTradeTurn. Check whether
			// technology actually changed hands during this conversation.
			int knownBefore = us.knownTechs.Count + human.knownTechs.Count;
			log.Information($"{us} proposes {human}: wants {want}, gives {give}");
			new MsgShowTradeOffer(us, human, want, give).send();
			await EngineStorage.WaitForMessageToEngine<MsgDiplomacyCompleted>();
			if (techTrade != null && us.knownTechs.Count + human.knownTechs.Count == knownBefore) {
				relationship.lastDeclinedTechTrade = techTrade;
			}
		}

		// What an AI at peace would propose another civ on its own, if
		// anything (our model; the Civ3 manual only says rulers propose
		// deals and may ask you to declare war on a third party). In order:
		// an alliance against an enemy of ours they are at peace with, a
		// mutual protection pact or a right of passage if we like them
		// enough to sign one for nothing, an embargo against an enemy of
		// ours, and else (unless we are furious with them) a resource we can
		// spare for one of theirs, gold or gold per turn, or maps and
		// contacts. We would accept each, see Player.WouldAcceptDealFrom.
		public static (TradeOffer aiWants, TradeOffer aiGives)? ProposalFor(Player us, Player them, GameData gameData) {
			if (!PlayerRelationship.TryGetRelationship(us, them, out PlayerRelationship relationship) || relationship.AtWar()) {
				return null;
			}
			if (ProposedRecently(relationship, gameData.turn) || relationship.lastRenewalTurn == gameData.turn
					|| relationship.lastTributeDemandTurn == gameData.turn) {
				return null;
			}

			Treaties.Options options = Treaties.Available(gameData, us, them);
			bool OurEnemy(Player x) => AtWar(us, x) && !AtWar(them, x);
			List<Func<TradeOffer>> candidates = new();
			candidates.AddRange(options.allianceTargets.Where(OurEnemy).Where(x => Treaties.NeedsAlly(gameData, us, x))
				.OrderByDescending(x => VictoryPlan.LaunchThreat(us, x, gameData))
				.ThenByDescending(x => Treaties.MilitaryLeader(gameData, us, x))
				.Select(x => (Func<TradeOffer>)(() => new() { allianceAgainst = x })));
			if (options.mutualProtection) {
				candidates.Add(() => new() { mutualProtection = true });
			}
			if (options.rightOfPassage) {
				candidates.Add(() => new() { rightOfPassage = true });
			}
			candidates.AddRange(options.embargoTargets.Where(OurEnemy)
				.Where(x => EconomicAI.EmbargoValue(gameData, us, them, x) > 0)
				.Select(x => (Func<TradeOffer>)(() => new() { embargoAgainst = x })));

			// An agreement binds both sides, so it goes in both offers.
			Func<TradeOffer> agreement = candidates.FirstOrDefault(make => Treaties.Price(us, them, make(), gameData) == 0);
			if (agreement != null) {
				return (agreement(), agreement());
			}
			return ResourceProposalFor(us, them, gameData) ?? KnowledgeTradeAI.Exchange(us, them, gameData);
		}

		private static (TradeOffer aiWants, TradeOffer aiGives)? ResourceProposalFor(Player us, Player them, GameData gameData) {
			if (Attitude.Of(us, them, gameData) == Attitude.Band.Furious) {
				return null;
			}
			foreach (Resource spare in Trade.ResourcesFor(gameData, us, them)) {
				var offer = EconomicAI.ResourceDeal(us, them, spare, gameData, proposal: true);
				if (offer != null) return (offer.Value.payment, offer.Value.goods);
			}
			return null;
		}

		private static async Task MaybeProposeToHumans(Player us, GameData gameData) {
			foreach (Player human in gameData.players.Where(p => p.isHuman && !p.defeated).ToList()) {
				var proposal = ProposalFor(us, human, gameData);
				if (proposal == null) {
					continue;
				}
				await ProposeToHuman(us, human, gameData, proposal.Value.aiWants, proposal.Value.aiGives);
				return;
			}
		}

		// Offers humans to renew the deals that ran out (see Trade.RenewalFor).
		private static async Task MaybeOfferRenewals(Player us, GameData gameData) {
			foreach (Player human in gameData.players.Where(p => p.isHuman && !p.defeated).ToList()) {
				var renewal = Trade.RenewalFor(gameData, us, human);
				if (renewal == null) {
					continue;
				}
				log.Information($"{us} offers {human} to renew: wants {renewal.Value.aiWants}, gives {renewal.Value.aiGives}");
				new MsgShowTradeOffer(us, human, renewal.Value.aiWants, renewal.Value.aiGives,
					"\"Our deal has run its course. Shall we renew it?\"").send();
				await EngineStorage.WaitForMessageToEngine<MsgDiplomacyCompleted>();
			}
		}

		// Asks those whose troops stand in our territory against the peace to
		// withdraw them (see Trespass): a human withdraws or declares war, an
		// AI withdraws or declares war on its own terms.
		public static async Task MaybeAskTrespassersToLeave(Player us, GameData gameData) {
			foreach (Player guest in gameData.players.Where(p => p != us && !p.defeated && !p.isBarbarians).ToList()) {
				List<MapUnit> trespassers = Trespass.VisibleTrespassers(us, guest);
				if (trespassers.Count == 0) {
					continue;
				}
				PlayerRelationship relationship = us.playerRelationships[guest.id];
				if (relationship.lastTrespassRequestTurn >= 0
					&& gameData.turn - relationship.lastTrespassRequestTurn < Trespass.TurnsBetweenRequests) {
					continue;
				}
				bool repeated = relationship.lastTrespassRequestTurn >= 0
					&& gameData.turn - relationship.lastTrespassRequestTurn < Trade.DealDuration(gameData);
				if (repeated) {
					relationship.attitudeMemory++;
				}
				relationship.lastTrespassRequestTurn = gameData.turn;
				log.Information($"{us} asks {guest} to withdraw {trespassers.Count} units from its territory");
				if (guest.isHuman) {
					new MsgLeaveTerritoryDemand(us, guest, trespassers[0].location, repeated).send();
					MsgLeaveTerritoryAnswer answer = await EngineStorage.WaitForMessageToEngine<MsgLeaveTerritoryAnswer>();
					Trespass.Answer(gameData, us, guest, answer.withdraw);
				} else {
					Trespass.AskAIToLeave(gameData, us, guest);
				}
			}
		}

		// Buy at most one missing resource. Prefer immediate production
		// needs, then barter and lower net cost among comparable sellers.
		public static void AttemptResourceTrades(Player us, GameData gameData) {
			if (us.isHuman) return;
			var priorities = VictoryPlan.Evaluate(us, gameData).PriorityResources(us, gameData);
			var offers = from seller in gameData.GetKnownRivals(us)
				where !seller.isHuman && seller.isIncludedInGame && !AtWar(us, seller)
				from resource in Trade.ResourcesFor(gameData, seller, us)
				let quote = EconomicAI.ResourceDeal(seller, us, resource, gameData)
				where quote.HasValue
				let deal = quote.Value
				orderby priorities.Contains(resource) descending,
					EconomicAI.InputPriority(us, resource, gameData) descending,
					resource.Category == ResourceCategory.STRATEGIC descending,
					deal.payment.resources.Count descending,
					(deal.payment.gold ?? 0) + (deal.payment.goldPerTurn ?? 0) * Trade.DealDuration(gameData)
				select (seller, deal.goods, deal.payment);
			foreach (var (seller, goods, payment) in offers.Take(1)) {
				us.ExecuteDeal(gameData, seller, goods, payment);
			}
		}

		// At most one demand in this turn's diplomatic phase.
		public static async Task MaybeDemandTribute(Player us, GameData gameData) {
			var (victim, demand) = Tribute.ChooseDemand(gameData, us);
			if (victim == null) return;
			var relation = us.playerRelationships[victim.id];
			relation.lastTributeDemandTurn = gameData.turn;
			relation.initiativeDelay = 32;
			log.Information($"{us} demands tribute from {victim}: {demand}");

			if (victim.isHuman) {
				victim.playerRelationships[us.id].attitudeMemory += Tribute.DemandResentment;
				new MsgTributeDemand(us, victim, demand).send();
				MsgTributeAnswer answer = await EngineStorage.WaitForMessageToEngine<MsgTributeAnswer>();
				if (answer.pay) {
					Tribute.Pay(gameData, us, victim, demand);
					return;
				}
			} else if (Tribute.TryConcede(gameData, us, victim, demand)) {
				return;
			}
			Tribute.Refused(gameData, us, victim);
		}

		// Sets up the cheapest embassy we can easily afford, one a turn.
		public static void MaybeEstablishEmbassy(Player us, GameData gameData) {
			int available = DomesticAI.SpendableGold(us, gameData);
			Player host = gameData.players
				.Where(p => Treaties.CanEstablishEmbassy(us, p, gameData) && Treaties.EmbassyCost(us, p) * 3 <= available)
				.OrderBy(p => Treaties.EmbassyCost(us, p))
				.FirstOrDefault();
			if (host != null) {
				Treaties.EstablishEmbassy(us, host, gameData);
			}
		}

		// The AI spies on humans only, as in Conquests (0x445510): its embassy
		// and its spy may each run a mission a turn while the treasury holds 64
		// gold per city, and it tries to plant a spy from 32 up. The building
		// that earns interest (Wall Street) keeps a further 1000 safe.
		public static List<Espionage.Result> MaybeRunEspionage(Player us, GameData gameData) {
			List<Espionage.Result> results = new();
			bool embassies = Espionage.CanSend(gameData, us, Espionage.Agent.Embassy);
			bool spies = Espionage.CanSend(gameData, us, Espionage.Agent.Spy);
			if (!embassies && !spies) {
				return results;
			}
			int banks = us.cities.Sum(c => c.constructed_buildings.Count(b =>
				b.building.HasWonderFlag(SaveBuilding.WonderFlag.TreasuryEarnsInterest) && b.building.IsActiveFor(us)));
			bool CanSpare(int perCity) => us.gold > us.cities.Count * perCity + (banks > 0 ? 1000 / banks : 0);
			void Run(Player rival, Espionage.Mission mission, City city, Espionage.Agent agent) {
				Espionage.Result result = Espionage.Execute(gameData, us, rival, mission, city, Espionage.Risk.Carefully, agent: agent);
				if (result != null) {
					results.Add(result);
				}
			}

			foreach (Player rival in gameData.players.Where(p => p.isHuman && p != us && !p.defeated
					&& us.playerRelationships.ContainsKey(p.id)).ToList()) {
				PlayerRelationship ours = us.playerRelationships[rival.id];
				if (embassies && ours.hasEmbassy && !ours.AtWar() && CanSpare(64)) {
					SpyOn(rival, Espionage.Agent.Embassy);
				}
				if (!spies || !CanSpare(32)) {
					continue;
				}
				if (!ours.hasSpy && !ours.plantSpyFailed
						&& Espionage.IsAvailable(gameData, us, rival, Espionage.Mission.PlantSpy, Espionage.Agent.Spy)
						&& GameData.rng.Next(ours.AtWar() ? 4 : 16) == 0) {
					Run(rival, Espionage.Mission.PlantSpy, null, Espionage.Agent.Spy);
				}
				if (ours.hasSpy && CanSpare(64)) {
					SpyOn(rival, Espionage.Agent.Spy);
				}
			}
			return results;

			// The worse the AI thinks of the rival, the likelier a mission
			// (0x4451e0): furious, one in two; gracious, hardly ever.
			void SpyOn(Player rival, Espionage.Agent agent) {
				PlayerRelationship ours = us.playerRelationships[rival.id];
				int range = Attitude.Of(us, rival, gameData) switch {
					Attitude.Band.Gracious => 200000,
					Attitude.Band.Polite => 20000,
					Attitude.Band.Cautious => 2000,
					Attitude.Band.Annoyed => 200,
					_ => 20,
				};
				if (ours.AtWar() || ours.spiesCaught > 0) {
					range /= 2;
				}
				Espionage.Mission? choice = GameData.rng.Next(range) switch {
					0 or 1 => Espionage.Mission.StealTech,
					2 => Espionage.Mission.StealWorldMap,
					3 => Espionage.Mission.StealPlans,
					4 or 5 => Espionage.Mission.Propaganda,
					6 or 7 => Espionage.Mission.Sabotage,
					8 or 9 => Espionage.Mission.ExposeSpy,
					_ => null,
				};
				if (choice is not Espionage.Mission mission || !Espionage.IsAvailable(gameData, us, rival, mission, agent)) {
					return;
				}
				City city = mission switch {
					Espionage.Mission.Propaganda => CityToSway(us, rival),
					Espionage.Mission.Sabotage => CityToSabotage(rival),
					_ => null,
				};
				bool worthwhile = mission switch {
					Espionage.Mission.StealTech => rival.knownTechs.Count > us.knownTechs.Count,
					Espionage.Mission.StealWorldMap => Trade.MapValue(gameData, rival, us, false) > 0,
					Espionage.Mission.ExposeSpy => Espionage.HasSpy(rival, us),
					_ => !Espionage.NeedsCity(mission) || city != null,
				};
				if (worthwhile) {
					Run(rival, mission, city, agent);
				}
			}
		}

		// The city whose citizens are the easiest to win over (0x44a6b0).
		internal static City CityToSway(Player us, Player rival) {
			int Score(City c) {
				int score = (c.residents.Count + c.residents.Count(r => r.nationality == us.civilization)) * 1000
					/ Math.Max(1, us.cities.Min(o => o.location.DistanceTo(c.location)));
				score = c.location.unitsOnTile.Count switch {
					0 => score * 3 / 2,
					1 => score,
					2 => score * 3 / 4,
					3 => score * 2 / 3,
					_ => score / 2,
				};
				if (c.IsCapital()) score /= 2;
				if (c.ActiveBuildings().Any(b => b.resistantToPropaganda)) score = score * 2 / 3;
				if (c.celebratingWeLoveTheKingDay) score = score * 3 / 4;
				if (c.isInCivilDisorder) score = score * 3 / 2;
				return score;
			}
			return rival.cities.MaxBy(Score);
		}

		// The city with the most shields to lose, those of a spaceship part
		// counting 16 times and of a great wonder 4 times (0x44a880).
		internal static City CityToSabotage(Player rival) {
			static int Score(City c) => c.itemBeingProduced is Building b
				? c.shieldsStored * (b.spaceshipPart != null ? 16 : 1) * (b.IsGreatWonder() ? 4 : 1)
				: c.shieldsStored;
			return rival.cities.Where(c => c.shieldsStored > 0).MaxBy(Score);
		}

		// Spend at most half the unreserved treasury per upgrade. In later
		// eras prioritize the strength gained per gold spent.
		public static int MaybeUpgradeUnits(Player us, GameData gameData) {
			int reserve = us.gold - DomesticAI.SpendableGold(us, gameData);
			int upgraded = 0;
			var candidates = us.units.Where(u => u.location?.cityAtTile?.owner == us)
				.Select(u => (unit: u, target: UnitUpgrade.Target(gameData, u)))
				.Where(pair => pair.target != null);
			bool modern = us.EraIndex() >= 2 && !us.isHuman;
			foreach (var (unit, target) in candidates
					.OrderByDescending(pair => modern ? ModernizationAI.UpgradeValue(pair.unit, pair.target) : pair.unit.unitType.defense)
					.ToList()) {
				if (UnitUpgrade.Cost(us, unit.unitType, target) <= (us.gold - reserve) / 2
						&& UnitUpgrade.Upgrade(gameData, unit)) {
					++upgraded;
				}
			}
			return upgraded;
		}

		// Ours: units that end their moves on an improved square of an enemy
		// pillage it, with the moves they have left.
		public static int PillageEnemySquares(Player us) {
			int pillaged = 0;
			foreach (MapUnit unit in us.units.Where(u => !u.IsInArmy()).ToList()) {
				Player tileOwner = unit.location?.OwningPlayer();
				if (tileOwner != null && tileOwner != us && !unit.isFortified && unit.CanPillage() && unit.Pillage()) {
					++pillaged;
				}
			}
			return pillaged;
		}

		public static int MaybeDraft(Player us, GameData gameData) {
			if (!IsInAnyWar(us, gameData.players)) {
				return 0;
			}
			int drafted = 0;
			foreach (City city in us.cities.ToList()) {
				if (city.turnsOfUnhappinessDueToDrafting > 0
					|| city.residents.Count <= gameData.rules.DraftMinimumCitySize
					|| city.location.unitsOnTile.Count(u => u.owner == us && u.CanDefendOnLand()) >= 2) {
					continue;
				}
				if (Draft.DraftUnit(gameData, city) is MapUnit unit) {
					log.Information($"{us} drafts {unit} in {city}");
					drafted++;
				}
			}
			return drafted;
		}

		// Compare all offers before paying anyone. A partner near the front
		// can contribute more than a distant army already fighting other wars.
		public static void MaybeRecruitAllies(Player us, GameData gameData) {
			if (us.isHuman) return;
			var rivals = gameData.GetKnownRivals(us).Where(p => p.isIncludedInGame).ToList();
			var enemies = rivals.Where(p => AtWar(us, p) && Treaties.NeedsAlly(gameData, us, p)).ToHashSet();
			if (enemies.Count == 0) {
				CampaignAI.ConsiderIntervention(us, gameData, rivals);
				return;
			}
			int budget = DomesticAI.SpendableGold(us, gameData) / 2;
			var launch = enemies.ToDictionary(enemy => enemy, enemy => VictoryPlan.LaunchThreat(us, enemy, gameData));
			var offers = new List<(Player ally, Player enemy, int price, double score)>();
			foreach (var ally in rivals.Where(p => !p.isHuman && !AtWar(us, p))) {
				if (!Reputation.TrustedWithCredit(ally, us) || Attitude.Of(us, ally, gameData) == Attitude.Band.Furious) {
					continue;
				}
				foreach (var enemy in Treaties.Available(gameData, us, ally).allianceTargets.Where(enemies.Contains)) {
					int? price = Treaties.Price(ally, us, new TradeOffer { allianceAgainst = enemy }, gameData);
					if (price == null || price > budget) {
						continue;
					}
					int fronts = rivals.Count(p => p != enemy && p != ally && AtWar(ally, p));
					bool nearby = ally.cities.Where(c => us.tileKnowledge.isTileKnown(c.location))
						.Any(c => enemy.cities.Any(t => us.tileKnowledge.isTileKnown(t.location)
							&& c.location.continent == t.location.continent
							&& c.location.DistanceTo(t.location) <= LandWarAI.OffensiveRadius));
					double score = launch[enemy] / 20.0 + Math.Log2(ally.CalculateMilitaryStrength() / us.CalculateMilitaryStrength())
						- PeaceTalks.Standing(us, enemy) + (nearby ? 2 : 0) - fronts
						- (AtWar(ally, enemy) ? 1 : 0) - (double)price.Value / Math.Max(1, budget);
					offers.Add((ally, enemy, price.Value, score));
				}
			}
			if (offers.Count == 0) {
				return;
			}
			var best = offers.OrderByDescending(o => o.score).ThenBy(o => o.price).First();
			TradeOffer theirSide = new() { allianceAgainst = best.enemy };
			TradeOffer ourSide = new() { allianceAgainst = best.enemy, gold = best.price > 0 ? best.price : null };
			us.ExecuteDeal(gameData, best.ally, theirSide, ourSide);
			var attack = launch[best.enemy] >= 80 ? CampaignAI.JointTarget(us, best.ally, best.enemy, capitalOnly: true) : null;
			(attack ?? CampaignAI.JointTarget(us, best.ally, best.enemy))?.Launch(gameData.turn);
		}

		// Sign at most one agreement. Prioritize a useful embargo, then
		// passage to the front, then mutually acceptable free agreements.
		public static TradeOffer MaybeMakeAgreementWithAIs(Player us, GameData gameData) {
			if (us.isHuman) return null;
			var embargo = EconomicAI.SeekEmbargo(us, gameData);
			if (embargo != null) return embargo;
			foreach (Player partner in gameData.players) {
				if (partner == us || partner.isHuman || partner.isBarbarians || partner.defeated || !partner.isIncludedInGame
					|| !us.playerRelationships.ContainsKey(partner.id) || AtWar(us, partner)) {
					continue;
				}
				Treaties.Options options = Treaties.Available(gameData, us, partner);
				if (!options.Any) {
					continue;
				}

				List<(TradeOffer offer, bool paid)> wanted = new();
				if (options.rightOfPassage && LeadsToAnEnemy(us, partner, gameData)) {
					wanted.Add((new() { rightOfPassage = true }, true));
				}
				if (options.mutualProtection) {
					wanted.Add((new() { mutualProtection = true }, false));
				}
				if (options.rightOfPassage) {
					wanted.Add((new() { rightOfPassage = true }, false));
				}

				foreach ((TradeOffer offer, bool paid) in wanted) {
					int? ours = Treaties.Price(us, partner, offer, gameData);
					int? theirs = Treaties.Price(partner, us, offer, gameData);
					if (!ours.HasValue || !theirs.HasValue) {
						continue;
					}
					if (paid ? theirs.Value > DomesticAI.SpendableGold(us, gameData) / 2 : ours.Value > 0 || theirs.Value > 0) {
						continue;
					}
					// An agreement binds both sides, so it goes in both offers.
					TradeOffer ourSide = new() {
						rightOfPassage = offer.rightOfPassage,
						mutualProtection = offer.mutualProtection,
					};
					if (theirs.Value > 0) {
						ourSide.gold = theirs.Value;
					}
					us.ExecuteDeal(gameData, partner, offer, ourSide);
					log.Information($"{us} and {partner} agree on {offer}");
					return offer;
				}
			}
			return null;
		}

		// Whether the partner's territory touches the territory of a civ we
		// are at war with, so that a right of passage opens a way to it.
		public static bool LeadsToAnEnemy(Player us, Player partner, GameData gameData) {
			HashSet<Player> enemies = gameData.players
				.Where(p => p != us && p != partner && !p.isBarbarians && !p.defeated && AtWar(us, p))
				.ToHashSet();
			if (enemies.Count == 0) {
				return false;
			}
			return gameData.map.tiles.Any(t => t.OwningPlayer() == partner
				&& t.neighbors.Values.Any(n => n != Tile.NONE && n.OwningPlayer() is Player owner && enemies.Contains(owner)));
		}

		private static void MaybeDoPriorityReevaluation(Player player) {
			if (player.turnsUntilPriorityReevaluation == 0) {
				log.Information("Re-evaluating strategic priorities for " + player);
				List<StrategicPriority> priorities = StrategicPriorityArbitrator.Arbitrate(player);
				player.strategicPriorityData.Clear();
				foreach (StrategicPriority priority in priorities) {
					player.strategicPriorityData.Add(priority);
				}
				player.turnsUntilPriorityReevaluation = 15 + GameData.rng.Next(10);

				string summary = string.Join(',', player.strategicPriorityData);
				log.Information($"Player {player.civilization.name} now has priorities of: {summary}. {player.turnsUntilPriorityReevaluation} turns until next re-evaluation");

				// Wake up any fortified units so our new strategy (if we have one)
				// takes effect.
				foreach (MapUnit u in player.units) {
					u.Wake();
				}
			} else {
				player.turnsUntilPriorityReevaluation--;
			}
		}

		public static void MaybePickTechToResearch(Player player, List<Tech> techs) {
			// AI players get no prompt, so they spend any free advances immediately.
			while (!player.isHuman && player.freeTechsRemaining > 0) {
				Tech freeTech = DomesticAI.ChooseResearch(player, EngineStorage.gameData, techs, free: true);
				if (freeTech == null || !player.ClaimFreeTech(EngineStorage.gameData, freeTech)) {
					break;
				}
			}

			if (player.currentlyResearchedTech != null && !player.knownTechs.Contains(player.currentlyResearchedTech))
				return;

			while (player.ResearchQueue.TryPeek(out Tech queued) && player.knownTechs.Contains(queued.id))
				player.ResearchQueue.Dequeue();

			if (player.ResearchQueue.Count == 0) {
				Tech next = DomesticAI.ChooseResearch(player, EngineStorage.gameData, techs);
				if (next == null) {
					log.Information($"Player {player.civilization.name} has no techs available to research.");
					player.SetCurrentlyResearchedTech(null);
					return;
				}
				player.AddTechItemToResearchQueue(next);
			}
			player.SetCurrentlyResearchedTech(player.ResearchQueue.Peek().id);
			log.Information($"Player {player.civilization.name} is researching {player.ResearchQueue.Peek().Name}.");
		}

		internal static void AssignForTurn(MapUnit unit, HashSet<MapUnit> assigned) {
			if (unit.currentAI is ExplorerAI explorer) {
				unit.owner.tileKnowledge.aiExplorationTargets.Remove(explorer.data.destination);
			}
			assigned.Add(unit);
			unit.automationTarget = null;
			unit.currentAI = null;
		}

		internal static async Task<HashSet<MapUnit>> DoUnitActions(Player player) {
			bool useAiPlanning = !player.isHuman;
			using var sight = useAiPlanning ? player.tileKnowledge.BatchAiMoves() : null;
			// Reorder the list so that settlers are second to last, giving our escorts a
			// chance to configure themselves without wasting a turn.
			// Finally reorder so that the workers are last, so in case a settler builds a new city,
			// they move to terraform a tile instead of wasting a turn (especially in the very first round in a new game).
			// Copy into an array to avoid collection-was-modified exceptions as
			// units are built or destroyed during the loop below.
			// Fill the armies waiting in cities first.
			foreach (MapUnit army in player.units.Where(u => u.IsArmy()).ToList()) {
				LeaderAI.FillArmy(army, player);
			}

			MapUnit[] orderedUnits = player.units
				.OrderBy(x => x.unitType.isSettler)
				.ThenBy(x => x.unitType.isWorker)
				.ToArray();

			// Any time we have an unescorted settler, wake up any other units
			// on the same tile to force us to re-evaluate whether they should
			// be an escort. Otherwise, can have perfectly fine escorts sitting
			// there fortified.
			foreach (MapUnit u in player.units) {
				if (u.currentAI is SettlerAI settlerAi && settlerAi.data.escort == null) {
					foreach (MapUnit uu in u.location.unitsOnTile) {
						uu.Wake();
					}
				}
			}

			// Resolve coordinated orders before giving the remaining units individual jobs.
			var assigned = await LandWarAI.Execute(player);
			await ScenarioAI.UseCaptives(player, assigned);
			await ScenarioAI.CollectFlags(player, EngineStorage.gameData, assigned);
			await CampaignAI.Muster(player, assigned);
			await NavalWarAI.Execute(player, assigned);
			if (useAiPlanning) {
				GarrisonAI.Reinforce(player, assigned);
				AirTransportAI.Execute(player, assigned, EngineStorage.gameData);
				FortificationAI.Man(player, assigned, EngineStorage.gameData);
			}
			if (player.units.Any(u => ModernizationAI.Bomber(u.unitType) && u.CanFlyMission())) {
				AirAI.ScoutForStrike(player, assigned, NavalWarAI.KnownTargets(player)
					.OrderByDescending(t => t.cityAtTile.id == player.campaign?.Objective));
			}
			SettlerLocationAI.WaitingSettlers waiting = null;
			WorkerAI.IdleWorkers idle = null;
			bool roadsReviewed = false;
			foreach (MapUnit unit in orderedUnits) {
				if (useAiPlanning && !roadsReviewed && unit.unitType.isWorker) {
					roadsReviewed = true;
					WorkerAI.CoordinateRoads(player, assigned);
				}
				// Units in an army move with it, and dead units don't move.
				if (assigned.Contains(unit) || unit.IsInArmy() || !player.units.Contains(unit)) {
					continue;
				}

				if (useAiPlanning && ScenarioFlags.Enabled(EngineStorage.gameData)) {
					if (unit.unitType.isFlag) continue;
					ScenarioFlags.Visit(EngineStorage.gameData, unit);
					if (VictoryLocationAI.Deliver(unit, EngineStorage.gameData) is { } delivery) {
						unit.Wake();
						unit.currentAI = delivery;
					} else if (unit.flagOrigin != null) {
						// Wait for a crossing or a safe route instead of losing the cargo in combat.
						AssignForTurn(unit, assigned);
						continue;
					}
				}

				// Don't waste time recalculating behaviors for fortified units.
				// This means we'll have to unfortify all our units after
				// interesting events like war declarations, but this seems like
				// a good tradeoff for faster turns.
				if (unit.isFortified) {
					continue;
				}

				if (useAiPlanning && unit.unitType.isSettler && await SettlementAI.TryRecover(unit)) {
					waiting = null;
					idle = null;
					continue;
				}

				if (unit.automationTarget != null) {
					waiting = null;
					idle = null;
					if (await unit.ContinueAutomationTarget()) continue;
				}

				// For each unit, if there's already an AI task assigned, it will attempt to complete its goal.
				// It may fail due to conditions having changed since that goal was assigned; in that case it will
				// get a new task to try to complete.
				//
				// Cap our attempts at 2 to avoid getting stuck in bad situations.
				for (int attempt = 0; attempt < 2; ++attempt) {
					if (unit.currentAI == null) {
						if (useAiPlanning && unit.unitType.isSettler)
							waiting ??= new(player);
						if (useAiPlanning && unit.unitType.isWorker)
							idle ??= new();
						unit.currentAI = GetAIForUnit(unit, player, waiting, idle);
					}

					// Only waiting for an escort leaves the map unchanged. Drop
					// scores before any move, city founding or other action.
					if (waiting != null && (unit.currentAI is not SettlerAI settler || !settler.WaitsForEscort(unit)))
						waiting = null;
					if (idle != null && unit.currentAI is not WorkerAI { HasNoPlan: true })
						idle = null;

					// If the unit is still the process of doing its plan, allow
					// it to continue next turn.
					UnitAI.Result result = await unit.currentAI.PlayTurn(player, unit);
					if (result == UnitAI.Result.InProgress) {
						break;
					}

					if (result == UnitAI.Result.Error) {
						unit.currentAI = null;
						break;
					}

					if (unit.hitPointsRemaining <= 0 || unit.isFortified) {
						unit.currentAI = null;
						break;
					}

					// Otherwise we need a new plan for next turn. Pick it now
					// to avoid things like new units being preferred for
					// exploration instead of units already far away from home
					// for exploration.
					unit.currentAI = GetAIForUnit(unit, player);
				}

				player.tileKnowledge.AddTileToKnown(unit.location, recomputeActiveTiles: true);
			}
			return assigned;
		}

		public static UnitAI GetAIForUnit(MapUnit unit, Player player) => GetAIForUnit(unit, player, null);

		private static UnitAI GetAIForUnit(MapUnit unit, Player player, SettlerLocationAI.WaitingSettlers waiting,
				WorkerAI.IdleWorkers idle = null) {
			//figure out an AI behavior
			//TODO: Use strategies, not names
			if (unit.IsAirUnit()) {
				return new AirAI();
			} else if (unit.unitType.canCarryAircraft) {
				return new CarrierAI();
			} else if (NukeSubAI.Wanted(player, unit)) {
				return new NukeSubAI();
			} else if (unit.IsMissile()) {
				return new MissileAI();
			} else if (unit.unitType.isLeader) {
				return new LeaderAI(unit, player);
			} else if (unit.unitType.isKing) {
				return new KingAI(unit, player);
			} else if (unit.IsArmy() && !unit.IsCombatUnit()) {
				// An empty army waits to be filled.
				return new DefenderAI(DefenderAI.MakeAiDataForDefendInPlace(unit, player));
			} else if (unit.unitType.isSettler) {
				// By ability: the names are in the language of the edition.
				return new SettlerAI(SettlerAI.MakeAiData(unit, player, waiting));
			} else if (unit.unitType.isWorker) {
				return new WorkerAI(WorkerAI.MakeAiData(unit, player, idle: idle));
			} else if (unit.location.cityAtTile != null && unit.CanDefendOnLand() && unit.location.unitsOnTile.Count(u => u.CanDefendOnLand() && u != unit) == 0) {
				return new DefenderAI(DefenderAI.MakeAiDataForDefendInPlace(unit, player));
			} else if (LandWarAI.IsArtillery(unit.unitType)) {
				// Guns without a target wait for a covered position next turn.
				return new DefenderAI(DefenderAI.MakeAiDataForDefendInPlace(unit, player));
			} else if (VictoryLocationAI.ShouldHold(unit, player)) {
				return VictoryLocationAI.Hold(unit);
			} else if (FortificationAI.ShouldHold(unit, player)) {
				return FortificationAI.Hold(unit);
			} else if (VictoryLocationAI.MaybeTake(unit, player) is VictoryLocationAI takeLocation) {
				return takeLocation;
			} else if (GetCombatAIIfUnitCanAttackNearbyBarbCamp(unit, player) is UnitAI unitAI && unitAI != null) {
				return unitAI;
			}

			// Ships with no naval orders can keep charting the coast.
			if (!unit.IsWaterUnit() && IsInAnyWar(player, EngineStorage.gameData.players)) {
				// Priority 1: ensure we don't have any unguarded cities.
				//
				// If this is an offensive unit only go defend if there are
				// fewer than 3 units in a city, otherwise consider offensive
				// action.
				int minDefenders = unit.unitType.attack >= unit.unitType.defense ? 3 : int.MaxValue;
				DefenderAIData maybeDefend = DefenderAI.MakeAiDataForDefendAtRiskCity(unit, player, minDefenders);
				if (maybeDefend != null) {
					return new DefenderAI(maybeDefend);
				}

				// Priority 2: go on the offensive.
				CombatAIData maybeCombat = CombatAI.MakeAiData(unit, player);
				if (maybeCombat != null) {
					return new CombatAI(maybeCombat);
				}

				// Priority 3: defend our cities.
				return new DefenderAI(DefenderAI.MakeAiDataForDefendAtRiskCity(unit, player, minDefenders: int.MaxValue));
			}

			// If there's an unescorted settler, escort it.
			EscortAIData? maybeEscortData = EscortAI.MaybeMakeAiData(unit, player);
			if (maybeEscortData != null) {
				return new EscortAI(maybeEscortData);
			}

			// As long as we don't have too many explorers yet of this unit's
			// type (land vs sea), start a new exploring unit.
			int numRelevantExplorers = 0;
			int maxExplorers = unit.IsLandUnit() ? MAX_LAND_EXPLORERS : MAX_WATER_EXPLORERS;
			foreach (MapUnit u in player.units) {
				if (u.currentAI is ExplorerAI && u.IsLandUnit() == unit.IsLandUnit()) {
					++numRelevantExplorers;
				}
			}

			if (numRelevantExplorers < maxExplorers) {
				ExplorerAIData? maybeAiData = ExplorerAI.MaybeMakeAiData(unit, player);
				if (maybeAiData != null) {
					return new ExplorerAI(maybeAiData);
				}
			}

			//Nowhere to explore or too many explorers.  What to do now?
			//Priority 1: Adequate defense of cities.
			//Priority 2: Clearing out barbs
			//Priority 3: Defending chokepoints
			//Priority 4: ???
			//Priority 5: Profit!
			//(Realistically, as we evolve there will be a lot of options, such as defending borders from barbs, preparing attackers on other civs, defending
			//resources.  I expect we'll have some sort of arbiter that decides between competing priorities, with each being given a score as to how important
			//they are, including a weight by how far away the task is.  But this will evolve gradually over a long time)

			//As of today (4/7/2022), let's tackle just one of those - adequate defense of cities.  The AI is really good at losing cities to barbs right now,
			//and that's a problem.
			return new DefenderAI(DefenderAI.MakeAiDataForDefendAtRiskCity(unit, player, minDefenders: int.MaxValue));
		}

		private static UnitAI GetCombatAIIfUnitCanAttackNearbyBarbCamp(MapUnit unit, Player player) {
			if (unit.unitType.attack <= 0) {
				return null;
			}

			// Preserve discovery order for ties within the three-square search.
			var reachableBarbCampsTiles = NearbyCamps(unit, player);

			Tile closestBarbCamp = Tile.NONE;
			int closestBarbDistance = int.MaxValue;
			foreach (Tile t in reachableBarbCampsTiles) {
				int crowDistance = t.DistanceTo(unit.location);
				if (crowDistance < closestBarbDistance) {
					closestBarbCamp = t;
					closestBarbDistance = crowDistance;
				}
			}

			if (closestBarbDistance <= 3) {
				CombatAIData caid = new CombatAIData();
				caid.destination = closestBarbCamp;

				PathingAlgorithm algorithm = PathingAlgorithmChooser.GetAlgorithm(unit);
				caid.path = algorithm.PathFrom(unit.location, closestBarbCamp, unit);
				log.Information($"Set unit {unit} to take out barb camp at {closestBarbCamp}");
				return new CombatAI(caid);
			}
			return null;
		}

		internal static IEnumerable<Tile> NearbyCamps(MapUnit unit, Player player) {
			foreach (var tile in player.tileKnowledge.knownTiles)
				if (tile.HasBarbarianCamp() && tile.DistanceTo(unit.location) <= 3 && unit.CanEnter(tile))
					yield return tile;
		}

		internal static async Task AttemptTrading(Player us) {
			GameData gD = EngineStorage.gameData;

			log.Information($"{us} is checking for trading opportunities");
			if (us.isHuman) return;
			foreach (Player them in gD.GetKnownRivals(us)) {
				if (!them.isIncludedInGame || AtWar(us, them)
					|| (them.isHuman && ProposedRecently(us.playerRelationships[them.id], gD.turn))) {
					continue;
				}

				var offer = EconomicAI.TechnologyExchange(us, them, gD);
				if (offer == null) continue;
				var (weWant, weGive) = offer.Value;
				if (them.isHuman) {
					await ProposeToHuman(us, them, gD, weWant, weGive);
				} else {
					us.ExecuteDeal(gD, them, weWant, weGive);
				}
			}
		}

		internal static void AdjustSliders(Player player, int reserve, City stocking) {
			// Start with all commerce allocated to taxes.
			player.luxuryRate = 0;
			player.scienceRate = 0;
			player.taxRate = 10;

			// Increase the luxury slider until only a small handful of cities
			// are unhappy (sometimes making all cities happy with the luxury
			// slider is too expensive and it's easier to just use entertainers
			// there).
			while (player.luxuryRate < MAX_AI_LUXURY_SLIDER && NeedsMoreLuxuries(player)) {
				++player.luxuryRate;
				--player.taxRate;
			}

			// Fix up any remaining unhappy cities.
			FixRemainingUnhappyCities(player, stocking);
			CityTileAssignmentAI.ShareFoodTiles(player, EngineStorage.gameData);
			RelieveFoodShortages(player, EngineStorage.gameData, MAX_AI_LUXURY_SLIDER);

			DomesticAI.TrimLuxuryBudget(player, EngineStorage.gameData);
			DomesticAI.SetResearchBudget(player, EngineStorage.gameData, reserve);

			// A lower luxury rate may have turned the farmer into an
			// entertainer. Once the final rates are known, retry the field
			// exchange if the city is back at subsistence. Stockpile checks
			// order, research and solvency again at those rates.
			if (stocking != null && stocking.FoodGrowthPerTurn() == 0)
				CityTileAssignmentAI.Stockpile(stocking, EngineStorage.gameData);

			log.Information($"{player} slider values: Science: {player.scienceRate}, Luxury: {player.luxuryRate}, Tax: {player.taxRate}");
		}

		// A scientist or tax collector can be keeping order too: specialists
		// do not count as unhappy laborers. Try at most two slider steps.
		internal static void RelieveFoodShortages(Player player, GameData game, int maxLuxury) {
			int initial = player.luxuryRate;
			if (initial >= maxLuxury || player.government.transitionType)
				return;
			var hungry = player.cities.Where(c => {
				int surplus = c.FoodGrowthPerTurn();
				if (surplus >= 0)
					return false;
				// Don't sacrifice a productive specialist and raise costs empire-wide
				// while local food stores can absorb a temporary shortage.
				bool starving = c.residents.Count > 1 && c.foodStored + surplus < 0;
				return c.residents.Any(r => !r.isResisting && (r.citizenType.Luxuries > 0
					|| (starving && !r.citizenType.IsDefaultCitizen)));
			}).ToList();
			if (hungry.Count == 0)
				return;

			// Even a smaller deficit can save a resident this turn when
			// the granary covers the remainder. Compare the whole group so
			// shifting a shortage to a neighbour is not counted as relief.
			int AtRisk() => hungry.Count(c => c.residents.Count > 1 && c.foodStored + c.FoodGrowthPerTurn() < 0);
			int threatened = AtRisk();
			for (int rate = initial + 1; rate <= Math.Min(initial + 2, maxLuxury); ++rate) {
				player.luxuryRate = rate;
				player.taxRate = 10 - rate - player.scienceRate;
				foreach (City city in hungry)
					city.ReassignCitizens(game, manageMoods: true);
				int remaining = AtRisk();
				if ((remaining < threatened || (remaining == threatened && hungry.Any(c => c.FoodGrowthPerTurn() >= 0)))
						&& player.gold + player.CalculateGoldPerTurn() >= 0)
					return;
			}
			player.luxuryRate = initial;
			player.taxRate = 10 - initial - player.scienceRate;
			foreach (City city in hungry)
				city.ReassignCitizens(game, manageMoods: true);
		}

		// Above 30%, reserve national spending for widespread unrest.
		// Local specialists handle isolated towns. RelieveFoodShortages
		// can still go higher if those specialists leave too few farmers.
		internal static bool NeedsMoreLuxuries(Player player) {
			int unhappyCities = 0;
			foreach (City city in player.cities) {
				City.Mood cityMood = city.RecalculateCitizenMoods(EngineStorage.gameData);
				if (cityMood == City.Mood.Unhappy) {
					++unhappyCities;
				}
			}
			int weight = player.luxuryRate >= 3 ? 3 : 10;
			return unhappyCities * weight > player.cities.Count;
		}

		// In each city, reassign citizens, managing moods, to ensure that we
		// don't have any cities that will riot.
		private static void FixRemainingUnhappyCities(Player player, City stocking) {
			foreach (City city in player.cities) {
				// Preserve this harvest's extra field unless the new luxury
				// rate requires a different assignment to keep order.
				if (city == stocking && city.RecalculateCitizenMoods(EngineStorage.gameData) != City.Mood.Unhappy)
					continue;
				city.ReassignCitizens(EngineStorage.gameData, manageMoods: true);
			}
		}
	}
}
