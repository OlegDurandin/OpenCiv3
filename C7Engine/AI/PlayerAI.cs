using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.AIData;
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

		public static async Task PlayTurn(Player player, GameData gameData) {
			if (player.isHuman || player.isBarbarians || !player.isIncludedInGame) {
				return;
			}
			DomesticAI.FinishRevolution(player, gameData);

			Stopwatch stopwatch = new Stopwatch();
			stopwatch.Start();
			log.Information("-> Begin " + player.civilization.cityNames[0] + " turn");

			// Deals that have run their course end at the end of the turn, see
			// Trade.ExpireDeals.
			MaybeMakePeaceWithOtherAIs(player, gameData);
			await MaybeOfferPeaceToHumans(player, gameData);
			MaybeEstablishEmbassy(player, gameData);
			if (GameData.rng.Next(100) < 10) {
				MaybeRunEspionage(player, gameData);
			}
			foreach ((Player partner, MultiTurnDeal agreement) in Treaties.ReviewAgreements(player, gameData)) {
				if (partner.isHuman) {
					new MsgAgreementCancelled(player, partner, Treaties.OfferFor(agreement, gameData)).send();
				}
			}
			if (GameData.rng.Next(100) < 10) {
				await MaybeDemandTribute(player, gameData);
			}
			if (GameData.rng.Next(100) < 10) {
				await MaybeProposeToHumans(player, gameData);
			}
			await MaybeAskTrespassersToLeave(player, gameData);
			MaybeDraft(player, gameData);
			await MaybeOfferRenewals(player, gameData);
			if (GameData.rng.Next(100) < 20) {
				MaybeRecruitAllies(player, gameData);
			}
			if (GameData.rng.Next(100) < 20) {
				MaybeMakeAgreementWithAIs(player, gameData);
			}
			CampaignAI.Review(player, gameData);
			MaybeDoPriorityReevaluation(player);
			MaybePickTechToResearch(player, gameData.techs);

			// Roughly every 4 turns, see if there are trades to be made.
			if (GameData.rng.Next(100) < 25) {
				await AttemptTrading(player);
				AttemptResourceTrades(player, gameData);
			}

			VictoryPlan.Evaluate(player, gameData).ScheduleLaunch(player, gameData);
			MaybeUpgradeUnits(player, gameData);
			await DoUnitActions(player);
			PillageEnemySquares(player);

			// Before ending the turn, adjust our sliders. We do this after unit
			// moves so that any worker moves that finished during the unit moves
			// will be usable (like if a luxury got hooked up).
			int reserve = DomesticAI.ConsiderRevolution(player, gameData);
			AdjustSliders(player, reserve);
			if (DomesticAI.SurplusGarrison(player, gameData) is MapUnit surplus) {
				await gameData.DisbandUnit(surplus);
				DomesticAI.SetResearchBudget(player, gameData, reserve);
			}

			log.Information("-> End " + player.civilization.cityNames[0] + $" turn {stopwatch.ElapsedMilliseconds} milliseconds");
		}

		// AIs at war make peace once both are willing to talk and agree on
		// the price (see PeaceTalks). Check the treasury before signing.
		public static void MaybeMakePeaceWithOtherAIs(Player us, GameData gameData) {
			foreach (Player them in gameData.players) {
				if (them == us || them.isHuman || them.isBarbarians || them.defeated || !them.isIncludedInGame) {
					continue;
				}
				if (!us.playerRelationships.ContainsKey(them.id) || !AtWar(us, them)) {
					continue;
				}
				if (!us.WillAcceptCommunicationFrom(them, gameData.turn) || !them.WillAcceptCommunicationFrom(us, gameData.turn)) {
					continue;
				}

				int? ourPrice = PeaceTalks.Price(us, them, gameData);
				int? theirPrice = PeaceTalks.Price(them, us, gameData);
				if (!ourPrice.HasValue || !theirPrice.HasValue || ourPrice.Value + theirPrice.Value > 0
					|| ourPrice.Value > Math.Max(0, them.gold) || theirPrice.Value > Math.Max(0, us.gold)) {
					continue;
				}

				SignPeaceAfterWar(us, them, gameData);
				if (ourPrice.Value > 0) {
					PayForPeace(them, us, ourPrice.Value);
				} else if (theirPrice.Value > 0) {
					PayForPeace(us, them, theirPrice.Value);
				}

				// Our war priorities are no longer valid.
				us.turnsUntilPriorityReevaluation = 0;
				them.turnsUntilPriorityReevaluation = 0;
			}
		}

		private static void PayForPeace(Player payer, Player receiver, int price) {
			payer.gold -= price;
			receiver.gold += price;
			log.Information($"{payer} paid {receiver} {price} gold for peace");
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
			if (gameData.AreInLockedWar(us, human) || !us.WillAcceptCommunicationFrom(human, gameData.turn)) {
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

			TradeOffer aiWants = new() { partOfPeaceTreaty = true };
			TradeOffer aiGives = new() { partOfPeaceTreaty = true };
			if (price.Value > 0 && human.gold >= price.Value) {
				aiWants.gold = price.Value;
			} else if (price.Value > 0) {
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
			} else if (price.Value < 0 && us.gold > 0) {
				aiGives.gold = Math.Min(-price.Value, us.gold);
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
		// spare for one of theirs, gold or gold per turn. We would accept
		// each, see Player.WouldAcceptDealFrom.
		public static (TradeOffer aiWants, TradeOffer aiGives)? ProposalFor(Player us, Player them, GameData gameData) {
			if (!PlayerRelationship.TryGetRelationship(us, them, out PlayerRelationship relationship) || relationship.AtWar()) {
				return null;
			}
			if (ProposedRecently(relationship, gameData.turn)) {
				return null;
			}

			Treaties.Options options = Treaties.Available(gameData, us, them);
			bool OurEnemy(Player x) => AtWar(us, x) && !AtWar(them, x);
			List<Func<TradeOffer>> candidates = new();
			candidates.AddRange(options.allianceTargets.Where(OurEnemy).Where(x => Treaties.NeedsAlly(gameData, us, x))
				.OrderByDescending(x => Treaties.MilitaryLeader(gameData, us, x))
				.Select(x => (Func<TradeOffer>)(() => new() { allianceAgainst = x })));
			if (options.mutualProtection) {
				candidates.Add(() => new() { mutualProtection = true });
			}
			if (options.rightOfPassage) {
				candidates.Add(() => new() { rightOfPassage = true });
			}
			candidates.AddRange(options.embargoTargets.Where(OurEnemy).Select(x => (Func<TradeOffer>)(() => new() { embargoAgainst = x })));

			// An agreement binds both sides, so it goes in both offers.
			Func<TradeOffer> agreement = candidates.FirstOrDefault(make => Treaties.Price(us, them, make(), gameData) == 0);
			if (agreement != null) {
				return (agreement(), agreement());
			}
			return ResourceProposalFor(us, them, gameData);
		}

		private static (TradeOffer aiWants, TradeOffer aiGives)? ResourceProposalFor(Player us, Player them, GameData gameData) {
			if (Attitude.Of(us, them, gameData) == Attitude.Band.Furious) {
				return null;
			}
			Resource spare = Trade.ResourcesFor(gameData, us, them).FirstOrDefault();
			if (spare == null) {
				return null;
			}

			TradeOffer aiGives = new();
			aiGives.resources.Add(spare);
			TradeOffer aiWants = new();
			// No payments over time from a civ that broke its word.
			bool credit = Reputation.TrustedWithCredit(them);
			Resource wanted = !credit ? null : Trade.ResourcesFor(gameData, them, us)
				.OrderByDescending(r => r.Category == ResourceCategory.STRATEGIC)
				.FirstOrDefault();
			if (wanted != null) {
				aiWants.resources.Add(wanted);
			}

			int shortfall = aiGives.GoldEquivalentFor(gameData, us) - aiWants.GoldEquivalentFor(gameData, us);
			if (shortfall > 0) {
				int duration = Trade.DealDuration(gameData);
				int perTurn = (shortfall + duration - 1) / duration;
				if (them.gold >= shortfall) {
					aiWants.gold = shortfall;
				} else if (credit && perTurn <= Trade.MaxGoldPerTurn(them)) {
					aiWants.goldPerTurn = perTurn;
				} else {
					return null;
				}
			}
			return (aiWants, aiGives);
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

		// Gets a luxury or strategic resource we lack from another AI that has
		// one to spare: for one of ours if we have one they lack, topped up
		// with gold, or else for gold. One deal a turn.
		public static void AttemptResourceTrades(Player us, GameData gameData) {
			var priorities = VictoryPlan.Evaluate(us, gameData).PriorityResources(us, gameData);
			var offers = gameData.GetKnownRivals(us)
				.Where(p => !p.isHuman && p.isIncludedInGame && !AtWar(us, p))
				.SelectMany(p => Trade.ResourcesFor(gameData, p, us).Select(resource => (seller: p, resource)))
				.OrderByDescending(pair => priorities.Contains(pair.resource))
				.ThenByDescending(pair => pair.resource.Category == ResourceCategory.STRATEGIC);
			foreach (var (them, wanted) in offers) {
				TradeOffer weWant = new();
				weWant.resources.Add(wanted);
				TradeOffer weGive = new();
				Resource swap = Trade.ResourcesFor(gameData, us, them).FirstOrDefault();
				if (swap != null) {
					weGive.resources.Add(swap);
				}
				int shortfall = weWant.GoldEquivalentFor(gameData, them) - weGive.GoldEquivalentFor(gameData, them);
				if (shortfall > 0) {
					if (DomesticAI.SpendableGold(us, gameData) < shortfall) {
						continue;
					}
					weGive.gold = shortfall;
				}

				if (!them.WouldAcceptDealFrom(gameData, us, weGive, weWant)) {
					continue;
				}
				us.ExecuteDeal(gameData, them, weWant, weGive);
				return;
			}
		}

		// Demands tribute from someone weak we don't like, at most one a turn
		// (see Tribute).
		public static async Task MaybeDemandTribute(Player us, GameData gameData) {
			foreach (Player victim in gameData.players.ToList()) {
				TradeOffer demand = Tribute.DemandFor(us, victim, gameData);
				if (demand == null) {
					continue;
				}
				us.playerRelationships[victim.id].lastTributeDemandTurn = gameData.turn;
				log.Information($"{us} demands tribute from {victim}: {demand}");

				bool pays;
				if (victim.isHuman) {
					new MsgTributeDemand(us, victim, demand).send();
					MsgTributeAnswer answer = await EngineStorage.WaitForMessageToEngine<MsgTributeAnswer>();
					pays = answer.pay;
				} else {
					victim.playerRelationships[us.id].attitudeMemory += Tribute.DemandResentment;
					pays = Tribute.GivesIn(victim, us, gameData);
				}

				if (pays) {
					Tribute.Pay(gameData, us, victim, demand);
				} else {
					Tribute.Refused(gameData, us, victim, Tribute.AttacksWhenRefused(us, victim, gameData, GameData.rng.Next(100)));
				}
				return;
			}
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

		// Our model of the AI's spying: one mission a time, which it can easily
		// afford, against the rival it likes least: plant a spy, else steal a
		// technology carefully.
		public static Espionage.Result MaybeRunEspionage(Player us, GameData gameData) {
			IEnumerable<Player> rivals = gameData.players
				.Where(p => p != us && !p.isBarbarians && !p.defeated && us.playerRelationships.ContainsKey(p.id))
				.OrderByDescending(p => Attitude.Points(us, p, gameData));
			foreach (Player rival in rivals) {
				foreach ((Espionage.Mission mission, Espionage.Risk risk) in new[] {
					(Espionage.Mission.PlantSpy, Espionage.Risk.Immediate),
					(Espionage.Mission.StealTech, Espionage.Risk.Carefully),
				}) {
					if (!Espionage.IsAvailable(gameData, us, rival, mission)) {
						continue;
					}
					City city = Espionage.TargetCities(rival, mission).FirstOrDefault();
					int? cost = Espionage.Cost(gameData, us, rival, mission, city, risk);
					if (cost.HasValue && cost.Value * 3 <= DomesticAI.SpendableGold(us, gameData)) {
						return Espionage.Execute(gameData, us, rival, mission, city, risk);
					}
				}
			}
			return null;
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
			var rivals = gameData.GetKnownRivals(us).Where(p => p.isIncludedInGame).ToList();
			var enemies = rivals.Where(p => AtWar(us, p) && Treaties.NeedsAlly(gameData, us, p)).ToHashSet();
			if (enemies.Count == 0) {
				CampaignAI.ConsiderIntervention(us, gameData, rivals);
				return;
			}
			int budget = DomesticAI.SpendableGold(us, gameData) / 2;
			var offers = new List<(Player ally, Player enemy, int price, double score)>();
			foreach (var ally in rivals.Where(p => !p.isHuman && !AtWar(us, p))) {
				if (Attitude.Of(us, ally, gameData) == Attitude.Band.Furious) {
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
					double score = Math.Log2(ally.CalculateMilitaryStrength() / us.CalculateMilitaryStrength())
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
			CampaignAI.JointTarget(us, best.ally, best.enemy)?.Launch(gameData.turn);
		}

		// Our model of the agreements between AIs, one a call, with the first
		// AI that will sign: a right of passage through a civ whose land
		// touches an enemy's (paying for it, if it can easily), an embargo
		// against an enemy (likewise), and a pact or a right of passage that
		// both sides would sign for nothing.
		public static TradeOffer MaybeMakeAgreementWithAIs(Player us, GameData gameData) {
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
				wanted.AddRange(options.embargoTargets
					.Where(x => AtWar(us, x) && !AtWar(partner, x))
					.Select(x => (new TradeOffer { embargoAgainst = x }, true)));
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
						embargoAgainst = offer.embargoAgainst,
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
			unit.currentAI = null;
		}

		internal static async Task DoUnitActions(Player player) {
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
			await CampaignAI.Muster(player, assigned);
			await NavalWarAI.Execute(player, assigned);
			foreach (MapUnit unit in orderedUnits) {
				// Units in an army move with it, and dead units don't move.
				if (assigned.Contains(unit) || unit.IsInArmy() || !player.units.Contains(unit)) {
					continue;
				}

				// Don't waste time recalculating behaviors for fortified units.
				// This means we'll have to unfortify all our units after
				// interesting events like war declarations, but this seems like
				// a good tradeoff for faster turns.
				if (unit.isFortified) {
					continue;
				}

				// For each unit, if there's already an AI task assigned, it will attempt to complete its goal.
				// It may fail due to conditions having changed since that goal was assigned; in that case it will
				// get a new task to try to complete.
				//
				// Cap our attempts at 2 to avoid getting stuck in bad situations.
				for (int attempt = 0; attempt < 2; ++attempt) {
					if (unit.currentAI == null) {
						unit.currentAI = GetAIForUnit(unit, player);
					}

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
		}

		public static UnitAI GetAIForUnit(MapUnit unit, Player player) {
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
				return new SettlerAI(SettlerAI.MakeAiData(unit, player));
			} else if (unit.unitType.isWorker) {
				return new WorkerAI(WorkerAI.MakeAiData(unit, player));
			} else if (unit.location.cityAtTile != null && unit.CanDefendOnLand() && unit.location.unitsOnTile.Count(u => u.CanDefendOnLand() && u != unit) == 0) {
				return new DefenderAI(DefenderAI.MakeAiDataForDefendInPlace(unit, player));
			} else if (LandWarAI.IsArtillery(unit.unitType)) {
				// Guns without a target wait for a covered position next turn.
				return new DefenderAI(DefenderAI.MakeAiDataForDefendInPlace(unit, player));
			} else if (VictoryLocationAI.ShouldHold(unit, player)) {
				return VictoryLocationAI.Hold(unit);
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

			List<Tile> reachableBarbCampsTiles = player.tileKnowledge.AllKnownTiles()
				.Where(t => unit.CanEnter(t) && t.HasBarbarianCamp()).ToList();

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

		internal static async Task AttemptTrading(Player us) {
			GameData gD = EngineStorage.gameData;

			log.Information($"{us} is checking for trading opportunities");
			foreach (Player them in gD.players) {
				if (!TryGetRelationship(us, them, out var relationship) || relationship.AtWar()) {
					continue;
				}
				if (them.isHuman && ProposedRecently(relationship, gD.turn)) {
					continue;
				}

				// Figure out what techs are available for trading.
				List<Tech> techsTheyCanTrade = gD.techs.FindAll(x => {
					return them.knownTechs.Contains(x.id) && !us.knownTechs.Contains(x.id);
				});
				techsTheyCanTrade.Sort((a, b) => { return gD.TechCostFor(b, us).CompareTo(gD.TechCostFor(a, us)); });

				List<Tech> techsWeCanTrade = gD.techs.FindAll(x => {
					return us.knownTechs.Contains(x.id) && !them.knownTechs.Contains(x.id);
				});
				techsWeCanTrade.Sort((a, b) => { return gD.TechCostFor(b, them).CompareTo(gD.TechCostFor(a, them)); });

				// If we can't trade techs there's no point in continuing - we
				// can't yet trade anything else interesting.
				if (techsWeCanTrade.Count == 0 && techsTheyCanTrade.Count == 0) {
					continue;
				}

				TradeOffer weGive = new();
				Func<int> CalculateWeGiveValue = () => {
					return Math.Max(weGive.GoldEquivalentFor(gD, them), weGive.GoldEquivalentFor(gD, us));
				};
				TradeOffer weWant = new();
				Func<int> CalculateWeWantValue = () => {
					return Math.Min(weWant.GoldEquivalentFor(gD, them), weWant.GoldEquivalentFor(gD, us));
				};

				// Figure out the value of what we have available to trade.
				weGive.gold = DomesticAI.SpendableGold(us, gD);
				foreach (Tech t in techsWeCanTrade) {
					weGive.techs.Add(t);
				}
				int ourMaxPossibleOffer = CalculateWeGiveValue();

				// Going from the most to the least valuable valuable techs, see
				// if we can afford them. This greedy algorithm should be good
				// enough - we don't need perfect binpacking.
				foreach (Tech t in techsTheyCanTrade) {
					int cost = gD.TechCostFor(t, us);
					if (cost < ourMaxPossibleOffer) {
						weWant.techs.Add(t);
						ourMaxPossibleOffer -= cost;
					}
				}

				// Also ask for any gold we can get.
				weWant.gold = Math.Min(ourMaxPossibleOffer, DomesticAI.SpendableGold(them, gD));

				// At this point we are getting as much as we possibly can get
				// from the opponent. However, we might be overpaying, possibly
				// by a significant amount. Keep removing techs from our offer
				// as long as it doesn't make our offer worse than theirs.
				int theirOfferValue = CalculateWeWantValue();
				for (int i = 0; i < weGive.techs.Count;) {
					if (CalculateWeGiveValue() - gD.TechCostFor(weGive.techs[i], them) >= theirOfferValue) {
						weGive.techs.RemoveAt(0);
					} else {
						++i;
					}
				}

				// Now use any gold to even things out, if possible.
				int remainingDelta = Math.Max(0, CalculateWeGiveValue() - theirOfferValue);
				weGive.gold -= Math.Min(remainingDelta, weGive.gold.Value);

				// And ensure we minimize the total gold traded, to keep the
				// logs cleaner.
				int redundantGold = Math.Min(weGive.gold.Value, weWant.gold.Value);
				weGive.gold -= redundantGold;
				weWant.gold -= redundantGold;
				if (weGive.gold == 0) {
					weGive.gold = null;
				}
				if (weWant.gold == 0) {
					weWant.gold = null;
				}

				// Finally if the deal is too mismatched or only contains a swap
				// of gold, abandon it. Otherwise we can execute the deal.

				float tradeFactor = them.isHuman ? 1.0f : gD.gameDifficulty.AIToAITradeRate / 100.0f;
				if (CalculateWeGiveValue() > tradeFactor * CalculateWeWantValue()) {
					continue;
				}
				if (weGive.techs.Count == 0 && weWant.techs.Count == 0) {
					continue;
				}

				if (them.isHuman) {
					await ProposeToHuman(us, them, gD, weWant, weGive);
				} else {
					us.ExecuteDeal(gD, them, weWant, weGive);
				}
			}
		}

		private static void AdjustSliders(Player player, int reserve) {
			const int MAX_AI_LUXURY_SLIDER = 5;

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
			FixRemainingUnhappyCities(player);
			CityTileAssignmentAI.ShareFoodTiles(player, EngineStorage.gameData);
			RelieveFoodShortages(player, EngineStorage.gameData, MAX_AI_LUXURY_SLIDER);

			DomesticAI.TrimLuxuryBudget(player, EngineStorage.gameData);
			DomesticAI.SetResearchBudget(player, EngineStorage.gameData, reserve);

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

			for (int rate = initial + 1; rate <= Math.Min(initial + 2, maxLuxury); ++rate) {
				player.luxuryRate = rate;
				player.taxRate = 10 - rate - player.scienceRate;
				foreach (City city in hungry)
					city.ReassignCitizens(game, manageMoods: true);
				if (hungry.Any(c => c.FoodGrowthPerTurn() >= 0) && player.gold + player.CalculateGoldPerTurn() >= 0)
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
		private static void FixRemainingUnhappyCities(Player player) {
			foreach (City city in player.cities) {
				city.ReassignCitizens(EngineStorage.gameData, manageMoods: true);
			}
		}
	}
}
