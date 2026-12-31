using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.Lua;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using Xunit.Abstractions;
using CityEvent = C7GameData.GameData.CityEvent;

namespace EngineTests.AI;

public class ArchipelagoTest(ITestOutputHelper output) {
	// Optimistic snapshot at the lost harvest. Ignore danger, terrain work
	// and reservations to separate missing goods from missing road sections.
	private static string LuxuryRoute(City city, C7GameData.GameData game) {
		var player = city.owner;
		var local = city.GetLuxuries(game);
		var sources = player.cities.Where(c => c.location.continent == city.location.continent
			&& c.GetLuxuries(game).Keys.Any(r => !local.ContainsKey(r))).Select(c => c.location).ToHashSet();
		if (sources.Count == 0) return "no-source";
		PriorityQueue<Tile, int> queue = new();
		HashSet<Tile> seen = [city.location];
		queue.Enqueue(city.location, 0);
		while (queue.TryDequeue(out var tile, out int gaps)) {
			if (sources.Contains(tile)) return gaps.ToString();
			foreach (var next in tile.neighbors.Values) {
				if (!Tile.IsTileValid(next) || !player.tileKnowledge.isTileKnown(next) || !next.IsLand()
						|| (next.OwningPlayer() is Player owner && owner != player) || !seen.Add(next)) continue;
				queue.Enqueue(next, gaps + (next.HasCity() || next.IsRoaded() ? 0 : 1));
			}
		}
		return "no-route";
	}

	// Upper bound for the last harvest, using only free fields and this
	// town's own workers. Maximize trade for each worker count and yield,
	// then give all remaining specialists the best entertainment job.
	private static int MinimumLuxuryIncrease(City city, C7GameData.GameData game, int requiredFood) {
		var owner = city.owner;
		var entertainer = owner.GetKnownSpecialists(game).MaxBy(t => t.Luxuries);
		var laborer = game.citizenTypes.First(t => t.IsDefaultCitizen);
		var workers = city.residents.Where(r => !r.isResisting)
			.OrderBy(r => Resistance.AtWarWithHome(r, owner, game)).ToList();
		var plans = new Dictionary<(int count, int food), (int trade, List<Tile> fields)> { [(0, 0)] = (0, []) };
		foreach (var field in city.GetWorkableTiles().Where(t => t.personWorkingTile == null || t.personWorkingTile.city == city)) {
			int food = field.FoodYield(city).yield, trade = field.CommerceYield(city).yield;
			foreach (var (key, plan) in plans.ToArray()) {
				if (key.count >= workers.Count) continue;
				var next = (key.count + 1, Math.Min(requiredFood, key.food + food));
				if (!plans.TryGetValue(next, out var best) || plan.trade + trade > best.trade)
					plans[next] = (plan.trade + trade, [.. plan.fields, field]);
			}
		}

		var original = workers.Select(r => (r, r.citizenType, r.tileWorked, r.mood, r.hasImportedMood)).ToList();
		var rates = (owner.luxuryRate, owner.scienceRate, owner.taxRate);
		void ClearFields() {
			foreach (var r in workers)
				if (r.tileWorked != Tile.NONE) r.tileWorked.personWorkingTile = null;
		}
		try {
			for (int extra = 0; rates.luxuryRate + extra <= 10; ++extra) {
				owner.luxuryRate = rates.luxuryRate + extra;
				owner.scienceRate = Math.Max(0, rates.scienceRate - extra);
				owner.taxRate = 10 - owner.luxuryRate - owner.scienceRate;
				foreach (var (key, plan) in plans) {
					if (key.food < requiredFood || (entertainer == null && key.count < workers.Count)) continue;
					ClearFields();
					for (int i = 0; i < workers.Count; ++i) {
						var r = workers[i];
						r.citizenType = i < key.count ? laborer : entertainer;
						r.tileWorked = i < key.count ? plan.fields[i] : Tile.NONE;
						if (r.tileWorked != Tile.NONE) r.tileWorked.personWorkingTile = r;
					}
					if (city.RecalculateCitizenMoods(game) != City.Mood.Unhappy) return extra;
				}
			}
			return -1;
		} finally {
			ClearFields();
			(owner.luxuryRate, owner.scienceRate, owner.taxRate) = rates;
			foreach (var (r, job, tile, mood, imported) in original) {
				(r.citizenType, r.tileWorked, r.mood, r.hasImportedMood) = (job, tile, mood, imported);
				if (tile != Tile.NONE) tile.personWorkingTile = r;
			}
		}
	}

	private static C7GameData.GameData CreateGame(int seed, WorldCharacteristics.Landform landform) {
		var mode = GameMode.Load(PathUtils.GameModesDir, new GameMode.Config("civ3"));
		var save = mode.GetSave();
		save.Seed = seed;
		save.BarbarianInfo.barbarianActivity = BarbarianActivity.Roaming;
		var setup = new GameSetup {
			playerCivilization = save.Civilizations.First(c => !c.isBarbarian),
			difficulty = save.Difficulties[2],
			worldCharacteristics = new WorldCharacteristics {
				landform = landform,
				oceanCoverage = WorldCharacteristics.OceanCoverage.Percent_70,
				age = WorldCharacteristics.Age.Billion_4,
				climate = WorldCharacteristics.Climate.Normal,
				temperature = WorldCharacteristics.Temperature.Temperate,
				worldSize = new WorldSize {
					width = 60, height = 60, numberOfCivs = 8, distanceBetweenCivs = 6,
					techRate = 160, optimalNumberOfCities = 12
				}
			},
			opponents = Enumerable.Repeat(new SelectedOpponent { isRandom = true }, 7).ToList(),
			victoryConditions = new VictoryConditions {
				AllowConquestVictory = true, AllowDominationVictory = true, AllowCulturalVictory = true,
				AllowDiplomaticVictory = Environment.GetEnvironmentVariable("OC3_NO_UN") != "1", AllowSpaceRaceVictory = true
			}
		};
		EngineStorage.behaviors = mode.behaviors;
		setup.Populate(save);
		return save.ToGameData(mode.behaviors);
	}

	[Fact]
	public void StrategicDepositsSurviveLaterResourcePlacement() {
		var game = CreateGame(4242, WorldCharacteristics.Landform.Pangaea);
		// This crowded eight-player map has enough valid terrain for all
		// eight strategic types. Previously it ended with just one aluminum.
		foreach (var resource in game.Resources.Where(r => r.Category == ResourceCategory.STRATEGIC)) {
			var deposits = game.map.tiles.Where(t => t.Resource == resource).ToList();
			Assert.Equal(8 * resource.AppearanceRatio / 100, deposits.Count);
			Assert.All(deposits, tile => Assert.Contains(resource.Key, tile.overlayTerrainType.allowedResources));
		}
	}

	// OC3_ARCHIPELAGO_SEED=4242 dotnet test EngineTests -c Release --filter ArchipelagoTest --logger "console;verbosity=detailed"
	[SkippableFact]
	public async Task EightPlayersCompleteFiveHundredTurns() {
		Skip.IfNot(int.TryParse(Environment.GetEnvironmentVariable("OC3_ARCHIPELAGO_SEED"), out int seed),
			"Set OC3_ARCHIPELAGO_SEED to run a long AI game.");
		// Optional OC3_LANDFORM=Continents or Pangaea exercises land campaigns.
		var landform = Enum.Parse<WorldCharacteristics.Landform>(
			Environment.GetEnvironmentVariable("OC3_LANDFORM") ?? "Archipelago");
		var game = CreateGame(seed, landform);
		EngineStorage.InitializeGameDataForTests(game);
		EngineStorage.animationsEnabled = false;
		var observer = game.players.Single(p => p.isHuman);
		EngineStorage.uiControllerID = observer.id;
		observer.isHuman = false;
		game.observerMode = true;
		var players = game.players.Where(p => !p.isBarbarians && p.isIncludedInGame).ToList();
		Assert.Equal(8, players.Count);
		var starts = players.ToDictionary(p => p, p => p.units.First(u => u.unitType.isSettler).location.continent);
		var colonies = players.ToDictionary(p => p, _ => 0);
		// A short crossing can finish in one turn. Track the settlers on the
		// landing tile so even those short voyages count when they found a city.
		var landed = new Dictionary<Tile, Player>();
		int settlements = 0;
		var seen = new Dictionary<ID, Player>();
		int changes = 0;
		int cityTurns = 0, hunger = 0, disorder = 0, wealth = 0;
		int overseas = 0, overseasHunger = 0, overseasPorts = 0, starvation = 0;
		// Cities change hands more than once. Never charge the next ruler
		// for the previous garrison's last round of quelling.
		var quelled = new Dictionary<City, int>();
		int smallEmpireLosses = 0, evacuations = 0, returned = 0, fieldRelief = 0;
		var returning = new HashSet<string>();
		int conquests = 0, recentLosses = 0, firstHarvest = 0, resisting = 0, onReturn = 0, afterReturn = 0;
		int shortOfLand = 0, specialistsNeeded = 0, spareFields = 0, occupationReserves = 0;
		bool traceOccupation = Environment.GetEnvironmentVariable("OC3_TRACE_OCCUPATION") == "1";
		bool traceHunger = Environment.GetEnvironmentVariable("OC3_TRACE_HUNGER") == "1";
		var planned = new List<(City city, Player owner, int turn, int food)>();
		int stockpiles = 0, delivered = 0;
		game.cityEconomyTrace = (city, action) => {
			switch (action) {
				case CityEvent.OwnerChanged:
					if (city.lastConquestTurn != null) conquests++;
					quelled.Remove(city);
					break;
				case CityEvent.Stockpile:
					planned.Add((city, city.owner, game.turn, city.foodStored));
					break;
				case CityEvent.Quelled:
					quelled[city] = game.turn;
					break;
				case CityEvent.Starvation:
					if (city.owner.cities.Count <= 3) smallEmpireLosses++;
					int age = city.lastConquestTurn is int taken ? game.turn - taken : -1;
					int sinceReturn = quelled.TryGetValue(city, out int turnQuelled) ? game.turn - turnQuelled : -1;
					bool recent = age is >= 1 and <= 10;
					bool trace = traceHunger || (recent && traceOccupation);
					if (recent || trace) {
						// At Starvation the harvest has already been added. Replace
						// only the worked yields, holding the center and stores fixed.
						// These are upper bounds without any mood or budget constraints.
						var fields = city.GetWorkableTiles().Where(t => t.personWorkingTile == null || t.personWorkingTile.city == city)
							.Select(t => t.FoodYield(city).yield).OrderDescending().ToList();
						int workers = city.residents.Count(r => r.tileWorked != Tile.NONE);
						int active = city.residents.Count - city.ResisterCount();
						int balance = city.foodStored - city.residents.Where(r => r.tileWorked != Tile.NONE)
							.Sum(r => r.tileWorked.FoodYield(city).yield);
						int ceiling = balance + fields.Take(active).Sum();
						int current = balance + fields.Take(workers).Sum();
						if (trace && recent && sinceReturn == 0 && ceiling < 0) {
							// Independent upper bounds. Keep the same stores, center
							// and labor force, ignoring mood and time to build.
							var available = city.GetWorkableTiles();
							bool Local(Tile t) => t.personWorkingTile == null || t.personWorkingTile.city == city;
							var own = available.Where(Local).ToList();
							var open = city.GetWorkableTiles(includeOccupied: true).Where(Local);
							int Food(Tile t) => t.FoodYield(city).yield;
							int Best(IEnumerable<int> yields) => balance + yields.OrderDescending().Take(active).Sum();
							var water = game.Terraforms.Find(j => j.Improvement?.key == Tile.TileOverlays.IRRIGATION);
							int Irrigated(Tile t) => water != null && water.MeetsRequirements(city.owner, t)
								&& t.overlays.GetReplacementTarget(water) == null ? t.PreviewImprovement(water.Improvement).FoodYield(city).yield : Food(t);
							var forecasts = own.Select(t => (tile: t, food: Irrigated(t))).ToList();
							var farms = forecasts.Where(f => f.food > Food(f.tile)).Select(f => f.tile).ToList();
							var nearby = city.owner.units.Where(u => u.unitType.isWorker && !u.IsLoaded()
								&& farms.Any(t => t.continent == u.location.continent && t.DistanceTo(u.location) <= 4 && u.CanPerformTerraformAction(water, t)));
							output.WriteLine($"Land {game.turn} {city.name} missing={-ceiling} shared={Best(available.Select(Food))} "
								+ $"unblocked={Best(open.Select(Food))} irrigated={Best(forecasts.Select(f => f.food))} farms={farms.Count} "
								+ $"nearby={nearby.Count()} water={own.Count(t => !t.IsLand())} open={own.Count} active={active}");
						}
						if (recent) {
							recentLosses++;
							if (ceiling < 0) shortOfLand++;
							else if (current < 0) specialistsNeeded++;
							else spareFields++;
						}
						if (trace && recent && ceiling >= 0 && current < 0) {
							int nearbyWorkers = city.owner.units.Count(u => u.unitType.isWorker && !u.IsLoaded()
								&& u.location.continent == city.location.continent && u.location.DistanceTo(city.location) <= 6);
							output.WriteLine($"Luxury route {game.turn} {city.name} gaps={LuxuryRoute(city, game)} nearby={nearbyWorkers}");
						}
						if (trace && ceiling >= 0)
							output.WriteLine($"Harvest options {game.turn} {city.name} extra={MinimumLuxuryIncrease(city, game, -balance)} rate={city.owner.luxuryRate} tax={city.owner.taxRate} net={city.owner.CalculateGoldPerTurn()} gold={city.owner.gold}");
						if (trace)
							output.WriteLine($"{(recent ? "Occupation" : "Hunger")} {game.turn} {city.name} age={age} lastReturn={sinceReturn} "
								+ $"food={city.foodStored} net={city.FoodGrowthPerTurn()} pop={city.residents.Count} "
								+ $"active={active} workers={workers} lux={city.residents.Count(r => r.citizenType.Luxuries > 0)} "
								+ $"fields={string.Join(',', fields)} guards={Resistance.QuellingUnits(city)} "
								+ $"police={city.MilitaryPoliceCount()} rate={city.owner.luxuryRate} riot={city.isInCivilDisorder} "
								+ $"home={Resistance.HomeCountryUnhappiness(city, game)} trade={city.UsefulTileCommerce()} "
								+ $"ceiling={ceiling} current={current} government={city.owner.government.name} "
								+ $"besieged={CityTileAssignmentAI.FieldsOccupied(city)} granary={city.HasGranary()} "
								+ $"polluted={city.GetWorkableTiles().Count(t => t.HasPollution())} "
								+ $"goods={city.GetLuxuries(game).Count} temple={city.ActiveBuildings().Any(b => b.contentFacesInCity > 0)} "
								+ $"market={city.ActiveBuildings().Any(b => b.increasesLuxuryTrade)} "
								+ $"connected={game.GetTradeNetwork().ConnectedToCapital(city.owner, city)}");
					}
					if (age == 1) firstHarvest++;
					if (city.ResisterCount() > 0) resisting++;
					if (sinceReturn == 0) onReturn++;
					if (sinceReturn is >= 1 and <= 3) afterReturn++;
					break;
			}
		};
		int scienceTurns = 0, noScience = 0;
		int adoptionCuts = 0, emergencyCuts = 0;
		int sharedHarvests = 0, heldGrowth = 0;
		int anarchyLosses = 0, rescued = 0, paired = 0, trios = 0, sharedRescues = 0, sharedJobs = 0;
		int fundedHarvests = 0, divertedScience = 0, emergencySales = 0;
		int repairs = 0, recoveryFarms = 0, harvestHelpers = 0;
		int transitions = 0, restored = 0, restoredLosses = 0;
		var lastGovernment = new Dictionary<Player, Government>();
		var transitionLosses = new Dictionary<Player, int>();
		game.scenarioTrace = (owner, entry) => {
			if (entry == "fund-last-garrison") {
				emergencySales++;
				if (traceOccupation) output.WriteLine($"Emergency sale {game.turn} {owner.civilization.name}");
			} else if (entry is "harvest-taxes" or "harvest-science") {
				fundedHarvests++;
				if (entry == "harvest-science") divertedScience++;
			} else if (entry == "starvation") {
				starvation++;
				if (owner.government.transitionType) {
					anarchyLosses++;
					transitionLosses[owner] = transitionLosses.GetValueOrDefault(owner) + 1;
				}
			} else if (entry == "occupation-stockpile") {
				occupationReserves++;
			} else if (entry == "occupation-reserve-plan" && traceHunger) {
				output.WriteLine($"Planned reserve {game.turn} {owner.civilization.name}");
			} else if (entry == "occupation-specialist" && traceHunger) {
				output.WriteLine($"Reserve farmer {game.turn} {owner.civilization.name}");
			} else if (entry == "transition-share") {
				sharedHarvests++;
			} else if (entry == "transition-growth") {
				heldGrowth++;
			} else if (entry == "reserve-adoption") {
				adoptionCuts++;
			} else if (entry == "reserve-emergency") {
				emergencyCuts++;
			} else if (entry == "harvest-rescue") {
				rescued++;
			} else if (entry == "harvest-rest" && traceHunger) {
				output.WriteLine($"Rest farmer {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-reserves" && traceHunger) {
				output.WriteLine($"Farm loan {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-building" && traceHunger) {
				output.WriteLine($"Harvest building {game.turn} {owner.civilization.name}");
			} else if (entry == "fishing-harbor" && traceHunger) {
				output.WriteLine($"Fishing harbor {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-neighbor" && traceHunger) {
				output.WriteLine($"Replanned neighbor {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-shared-pair" && traceHunger) {
				output.WriteLine($"Shared pair {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-loan-plan" && traceHunger) {
				output.WriteLine($"Shared reserve {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-combined" && traceHunger) {
				output.WriteLine($"Combined harvest {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-police" && traceHunger) {
				output.WriteLine($"Harvest police {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-funded-plan" && traceHunger) {
				output.WriteLine($"Funded plan {game.turn} {owner.civilization.name} rate={owner.luxuryRate} "
					+ $"tax={owner.taxRate} science={owner.scienceRate} net={owner.CalculateGoldPerTurn()} gold={owner.gold}");
			} else if (entry == "harvest-replan" && traceHunger) {
				output.WriteLine($"Replanned harvest {game.turn} {owner.civilization.name}");
			} else if (entry == "field-relief" && traceHunger) {
				output.WriteLine($"Field relief {game.turn} {owner.civilization.name}");
			} else if (entry == "return-farm" && traceHunger) {
				output.WriteLine($"Return farm {game.turn} {owner.civilization.name}");
			} else if (entry == "preventive-irrigation" && traceHunger) {
				output.WriteLine($"Early farm {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-helper") {
				harvestHelpers++;
			} else if (entry == "harvest-jobs") {
				sharedJobs++;
				if (traceHunger) output.WriteLine($"Shared farm {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-rotation" && traceHunger) {
				output.WriteLine($"Local farm {game.turn} {owner.civilization.name}");
			} else if (entry.StartsWith("evacuation-board/")) {
				returning.Add(entry["evacuation-board/".Length..]);
				evacuations++;
			} else if (entry.StartsWith("return-port/") && returning.Remove(entry["return-port/".Length..])) {
				returned++;
			} else if (entry == "siege-supply") {
				fieldRelief++;
			} else if (entry == "harvest-pair") {
				paired++;
			} else if (entry == "harvest-trio") {
				trios++;
				if (traceOccupation) output.WriteLine($"Three specialists {game.turn} {owner.civilization.name}");
			} else if (entry == "harvest-shared") {
				sharedRescues++;
			} else if (entry == "recovery-farm") {
				recoveryFarms++;
			} else if (traceHunger && entry is "approach-pair" or "capture-pair" or "advance-road" or "harvest-road" or "advance-road-move" or "harvest-road-move") {
				output.WriteLine($"{entry} {game.turn} {owner.civilization.name}");
			} else if (entry == "supply-repair") {
				repairs++;
			}
		};
		int factories = 0, powered = 0, dirtyTurns = 0, cleaned = 0;
		var pollution = game.terrainImprovements.Single(i => i.key == Tile.TileOverlays.POLLUTION);
		HashSet<Tile> dirty = [];
		int metroTurns = 0, metroHunger = 0, metroRisk = 0;
		int atRisk = 0, insufficientTiles = 0, withEntertainers = 0;
		int shortOnWorkers = 0, withoutEntertainers = 0;
		long lostCommerce = 0, lostShields = 0;
		var sizes = new Dictionary<ID, int>();
		var irrigation = game.terrainImprovements.First(i => i.key == Tile.TileOverlays.IRRIGATION);
		int anarchy = 0, afterGrowth = 0, shared = 0, water = 0;
		int remote = 0, remoteHunger = 0, remoteLand = 0;
		long remoteProduction = 0, remoteWaste = 0, remoteCorruption = 0;
		int towns = 0, connected = 0, sources = 0, linked = 0, irrigated = 0;
		long population = 0, production = 0, research = 0;
		int budgets = 0, insolvent = 0, researching = 0, stalled = 0;
		int payments = 0, deficits = 0;
		var peaceStarts = new Dictionary<Player, int>();
		int peaceTurns = 0, peaceDeficits = 0, peaceResearch = 0, peaceStalls = 0;
		long peaceSupport = 0, peaceBeakers = 0;
		var governments = new Dictionary<Government, (int turns, int deficits, long support, long research)>();
		long shortfall = 0, luxuryRates = 0, paidSupport = 0;
		long support = 0, maintenance = 0, outputValue = 0, corruption = 0;
		var goals = new Dictionary<VictoryAim, int>();
		var wars = new HashSet<(Player, Player)>();
		var alliances = new HashSet<(Player, Player, ID, int)>();
		var defensivePacts = new HashSet<(Player, Player, int)>();
		var embargoes = new HashSet<(Player, Player, ID, int)>();
		int launchAlliances = 0, launchEmbargoes = 0;
		var deliveries = new HashSet<(Player, Player, DealSubType, string, int)>();
		int declarations = 0, peaceTreaties = 0;
		int patrolTurns = 0, deckTurns = 0, peakArsenal = 0;
		int carrierOrders = 0, carrierTurns = 0, eligiblePorts = 0, distantFronts = 0;
		int screenedDecks = 0, inStrikeRange = 0;
		var carrier = game.unitPrototypes.Single(u => u.name == "Carrier");
		int noEscortHull = 0, distantCover = 0, nearbyCover = 0, grouped = 0;
		int convoys = 0, escorted = 0, armedTransportCover = 0, militaryLandings = 0, portPressure = 0;
		var embarked = new HashSet<ID>();
		var manhattan = game.Buildings.Single(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsNuclearWeapons));
		var apollo = game.Buildings.Single(VictoryPlan.Apollo);
		var milestones = new HashSet<(Player, string)>();
		void Milestone(Player p, string name) {
			if (milestones.Add((p, name)))
				output.WriteLine($"Project turn {game.turn}: {p.civilization.name} {name}");
		}
		output.WriteLine($"Seed {seed}, {landform}, {starts.Values.Distinct().Count()} starting landmasses");
		TurnHandling.InitTurnData();
		await TurnHandling.AdvanceTurn();
		// Keep the 500-turn economic benchmark comparable. A full game
		// stops at the actual victory and records the winning condition.
		bool full = Environment.GetEnvironmentVariable("OC3_FULL_GAME") == "1";
		int limit = full ? game.timeOptions.turnLimit : 500;
		var capitals = new Dictionary<Player, City>();
		var capitalLoss = new Dictionary<Player, int>();
		int lostCapitals = 0, exposedTurns = 0, exposedDeficits = 0, exposedDebt = 0;
		int transitionBills = 0, transitionDeficits = 0;
		var adoption = new Dictionary<Player, int>();
		int restartBills = 0, restartDeficits = 0, restartDebt = 0, restartResearch = 0, restartStalls = 0;
		for (int turn = 1; turn <= limit; ++turn) {
			TurnHandling.OnEndTurn(observer);
			observer.hasPlayedThisTurn = true;
			await TurnHandling.AdvanceTurn();
			foreach (var win in EngineStorage.messagesToUI.OfType<MsgVictory>())
				output.WriteLine($"Victory on turn {game.turn}: {win.winner.civilization.name} ({win.victory.Header()})");
			EngineStorage.messagesToUI.Clear();
			Assert.Equal(turn, game.turn);
			// A plan is not a harvest. Check stores after growth and exclude
			// cities lost to another government before settlement.
			foreach (var plan in planned) {
				if (plan.turn >= turn || !plan.owner.cities.Contains(plan.city)) continue;
				stockpiles++;
				if (plan.city.foodStored > plan.food) delivered++;
			}
			planned.RemoveAll(plan => plan.turn < turn);
			foreach (var p in players.Where(p => p.cities.Count > 0 && p.EraIndex() >= 3)) {
				foreach (var project in new[] { manhattan, apollo }) {
					if (p.OwnsBuilding(project)) Milestone(p, project.name + " complete");
					else if (p.IsProducing(project)) Milestone(p, project.name + " ordered");
					else if (p.HasRequiredTechnology(project) && !ChooseProducible.Forbidden(p, project)
							&& p.cities.Any(c => project.CanProduce(c, c.GetAccessibleResources(game))))
						Milestone(p, project.name + " available");
				}
				if (p.cities.Any(c => c.itemBeingProduced is UnitPrototype { nuclearWeapon: true }))
					Milestone(p, "nuclear weapon ordered");
				if (p.units.Any(u => u.unitType.nuclearWeapon)) Milestone(p, "nuclear reserve");
				if (p.OwnsBuilding(apollo) && VictoryPlan.Evaluate(p, game).ProtectLead)
					Milestone(p, "protecting victory lead");
			}
			patrolTurns += game.mapUnits.Count(u => u.onAirSuperiority);
			foreach (var ship in game.mapUnits.Where(u => u.unitType.canCarryAircraft && u.location.IsWater() && !u.IsEmpty())) {
				deckTurns++;
				if (ship.location.unitsOnTile.Any(u => u.owner == ship.owner && NavalWarAI.Warship(u.unitType))) screenedDecks++;
				if (ship.location.unitsOnTile.Any(u => u.IsLoadedIn(ship) && ModernizationAI.Bomber(u.unitType)
					&& NavalWarAI.KnownTargets(ship.owner).Any(u.InOperationalRange))) inStrikeRange++;
			}
			peakArsenal = Math.Max(peakArsenal, game.mapUnits.Count(u => u.unitType.nuclearWeapon));
			carrierOrders += game.cities.Count(c => c.itemBeingProduced == carrier);
			carrierTurns += game.mapUnits.Count(u => u.unitType.canCarryAircraft);
			foreach (var p in players.Where(p => p.HasRequiredTechnology(carrier) && PlayerRelationship.IsInAnyWar(p, players))) {
				foreach (var port in p.cities.Where(c => c.location.NeighborsOcean() && carrier.CanProduce(c, c.GetAccessibleResources(game)))) {
					eligiblePorts++;
					if (ChooseProducible.WantsCarrier(p, port, true)) distantFronts++;
				}
			}
			// Turn snapshots miss same-turn crossings. Count soldiers only
			// after seeing them at sea, and exclude settlement voyages.
			foreach (var troop in game.mapUnits.Where(u => embarked.Contains(u.id) && !u.IsLoaded() && u.location.IsLand())) {
				if (troop.location.cityAtTile?.owner != troop.owner) militaryLandings++;
			}
			embarked.Clear();
			foreach (var ship in game.mapUnits.Where(u => u.IsWaterUnit() && u.location.IsWater() && !u.owner.isBarbarians)) {
				var tile = ship.location;
				if (NavalWarAI.Warship(ship.unitType) && tile.neighbors.Values.Any(t => Tile.IsTileValid(t)
					&& t.cityAtTile is City c && PlayerRelationship.AtWar(ship.owner, c.owner))) portPressure++;
				if (!NavalWarAI.Transport(ship.unitType) || ship.IsEmpty()) continue;
				var cargo = tile.unitsOnTile.Where(u => u.IsLoadedIn(ship)).ToList();
				if (cargo.Count == 0 || !cargo.All(u => u.IsLandUnit() && u.CanAttack() && !u.unitType.isSettler)) continue;
				embarked.UnionWith(cargo.Select(u => u.id));
				convoys++;
				if (tile.unitsOnTile.Any(u => u != ship && u.owner == ship.owner && NavalWarAI.Transport(u.unitType)
					&& !u.IsEmpty() && tile.unitsOnTile.Any(t => t.IsLoadedIn(u) && t.CanAttack() && !t.unitType.isSettler))) grouped++;
				if (tile.unitsOnTile.Any(u => u.owner == ship.owner && NavalWarAI.Warship(u.unitType))) escorted++;
				else if (tile.unitsOnTile.Any(u => u.owner == ship.owner && NavalWarAI.Transport(u.unitType)
					&& u.IsEmpty() && u.CanAttack())) armedTransportCover++;
				else {
					// Upper bound only. A nearby escort might have its own
					// convoy or be separated from us by land.
					var options = ship.owner.units.Where(u => !u.unitType.immobile && !u.IsLoaded() && u.CanAttack()
						&& (NavalWarAI.Warship(u.unitType) || NavalWarAI.Transport(u.unitType) && u.IsEmpty()));
					if (!options.Any()) noEscortHull++;
					else if (options.Any(u => u.location.DistanceTo(tile) <= u.MaxMovementPoints())) nearbyCover++;
					else distantCover++;
				}
			}
			// Snapshot each living pair once. Elimination isn't a peace treaty.
			for (int i = 0; i < players.Count; i++) {
				Player a = players[i];
				foreach (Player b in players.Skip(i + 1)) {
					if (a.defeated || b.defeated || !PlayerRelationship.TryGetRelationship(a, b, out var relation))
						continue;
					if (relation.AtWar()) {
						if (wars.Add((a, b))) declarations++;
					} else if (wars.Remove((a, b))) {
						peaceTreaties++;
						peaceStarts[a] = peaceStarts[b] = turn;
					}
					foreach (var deal in relation.multiTurnDeals) {
						if (deal.dealSubType == DealSubType.MutualProtectionPact)
							defensivePacts.Add((a, b, deal.turnStartDeal));
						if (deal.dealSubType is DealSubType.MilitaryAlliance or DealSubType.TradeEmbargo) {
							bool alliance = deal.dealSubType == DealSubType.MilitaryAlliance;
							var seenDeals = alliance ? alliances : embargoes;
							if (seenDeals.Add((a, b, deal.againstPlayer, deal.turnStartDeal))
									&& game.GetPlayer(deal.againstPlayer) is Player target
									&& Math.Max(VictoryPlan.LaunchThreat(a, target, game), VictoryPlan.LaunchThreat(b, target, game)) > 0) {
								if (alliance) launchAlliances++;
								else launchEmbargoes++;
							}
						}
						if (deal.dealSubType is DealSubType.ResourcePerTurn or DealSubType.LuxuryPerTurn)
							deliveries.Add((a, b, deal.dealSubType, deal.resourcePerTurn, deal.turnStartDeal));
					}
				}
			}
			foreach (var p in players) {
				if (p.LastSettlement is not { } payment) continue;
				payments++;
				// A palace relocation is not a loss. A second fall restarts the
				// window without counting any settlement twice.
				if (capitals.TryGetValue(p, out var previousCapital) && !p.cities.Contains(previousCapital)) {
					lostCapitals++;
					capitalLoss[p] = turn;
				}
				capitals.Remove(p);
				if (p.cities.Find(c => c.IsCapital()) is City currentCapital) capitals[p] = currentCapital;
				if (capitalLoss.TryGetValue(p, out int fell) && turn - fell < 10) {
					exposedTurns++;
					if (payment.Shortfall > 0) exposedDeficits++;
					exposedDebt += payment.Shortfall;
				}
				if (payment.Government.transitionType) {
					transitionBills++;
					if (payment.Shortfall > 0) transitionDeficits++;
				}
				// Count the first ten settlements after a treaty ends the last
				// active war. A new war or elimination cannot extend a window.
				if (peaceStarts.TryGetValue(p, out int signed)) {
					if (turn - signed >= 10 || p.defeated || PlayerRelationship.IsInAnyWar(p, game.players))
						peaceStarts.Remove(p);
					else {
						peaceTurns++;
						peaceSupport += payment.Support;
						if (payment.Shortfall > 0) peaceDeficits++;
						if (payment.Researching && !payment.Government.transitionType) {
							peaceResearch++;
							peaceBeakers += payment.Beakers;
							if (payment.Beakers == 0) peaceStalls++;
						}
					}
				}
				if (payment.Government.transitionType) {
					transitionLosses.TryAdd(p, 0);
				} else {
					if (transitionLosses.Remove(p, out int lost) && lastGovernment.TryGetValue(p, out var previous)) {
						transitions++;
					adoption[p] = turn;
						if (previous == payment.Government) {
							restored++;
							restoredLosses += lost;
						}
					}
					lastGovernment[p] = payment.Government;
					// Include the first normal bill and the next nine turns.
					if (adoption.TryGetValue(p, out int start) && turn - start < 10) {
						restartBills++;
						if (payment.Shortfall > 0) restartDeficits++;
						restartDebt += payment.Shortfall;
						if (payment.Researching) {
							restartResearch++;
							if (payment.Beakers == 0) restartStalls++;
						}
					}
				}
				if (payment.Researching && !payment.Government.transitionType) {
					scienceTurns++;
					if (payment.Beakers == 0) noScience++;
				}
				if (payment.Shortfall > 0) {
					deficits++;
					output.WriteLine($"Shortfall on turn {turn}, {p.civilization.name} under {payment.Government.name}: "
						+ $"{payment.Shortfall} unpaid gold, {payment.Support} support, "
						+ $"{payment.LuxuryRate} luxury steps, {payment.Beakers} beakers at settlement");
					if (traceOccupation) {
						foreach (var city in p.cities)
							output.WriteLine($"After payment: {city.name}, size {city.residents.Count}, stores {city.foodStored}, surplus {city.FoodGrowthPerTurn()}, shields {city.CurrentProductionYield().useful}, taxes {city.CurrentCommerceYield().taxes}, resistance {city.ResisterCount()}, building {city.itemBeingProduced?.name}");
						output.WriteLine("Paid units: " + string.Join(", ", p.units.Where(u => u.RequiresSupport()).GroupBy(u => u.unitType.name).Select(g => $"{g.Key} {g.Count()}")));
					}
				}
				shortfall += payment.Shortfall;
				luxuryRates += payment.LuxuryRate;
				paidSupport += payment.Support;
				var totals = governments.GetValueOrDefault(payment.Government);
				totals.turns++;
				if (payment.Shortfall > 0) totals.deficits++;
				totals.support += payment.Support;
				totals.research += payment.Beakers;
				governments[payment.Government] = totals;
			}
			// Count actual network access, not just roads on the destination.
			if (turn % 10 == 0) {
				var network = game.GetTradeNetwork();
				foreach (var p in players) {
					if (p.cities.Count == 0) continue;
					var goal = VictoryPlan.Evaluate(p, game).Aim;
					goals[goal] = goals.GetValueOrDefault(goal) + 1;
					var flows = p.AggregateFlows();
					budgets++;
					if (p.gold + flows.Netflows() < 0) insolvent++;
					if (p.currentlyResearchedTech != null && !p.government.transitionType) {
						researching++;
						if (flows.beakers == 0) stalled++;
					}
					support += flows.unitSupport;
					maintenance += flows.maintenance;
					outputValue += flows.taxes + flows.taxmenTaxes + flows.beakers + flows.happiness;
					corruption += flows.corrupted;
					var capital = p.cities.Find(c => c.IsCapital());
					foreach (var c in p.cities) {
						irrigated += c.residents.Count(r => r.tileWorked != Tile.NONE && r.tileWorked.HasIrrigation());
						if (capital == null || c == capital || !c.IsOnSameContinentAs(capital)) continue;
						towns++;
						if (network.ConnectedToCapital(p, c)) connected++;
					}
				}
				foreach (var t in game.map.tiles) {
					if (t.Resource.Category is not (ResourceCategory.LUXURY or ResourceCategory.STRATEGIC)
						|| !t.IsLand() || t.OwningPlayer() is not Player p || !players.Contains(p) || !p.KnowsAboutResource(t.Resource)) continue;
					sources++;
					if (network.HasTradeAccess(t, p, t.Resource)) linked++;
				}
			}
			// Sample tile state at turn boundaries. Count disappearances
			// separately from new pollution on other squares.
			cleaned += dirty.RemoveWhere(t => !t.HasPollution());
			foreach (var tile in game.map.tiles)
				if (tile.overlays.HasImprovement(pollution)) dirty.Add(tile);
			dirtyTurns += dirty.Count;
			foreach (var city in game.cities) {
				cityTurns++;
				var active = city.ActiveBuildings().ToHashSet();
				if (active.Any(b => b.productionBonus > 0 && !b.replacesOtherBuildings)) factories++;
				if (active.Any(b => b.replacesOtherBuildings && b.productionBonus > 0
						&& (b.requiredBuilding == null || active.Contains(b.requiredBuilding)))) powered++;
				int surplus = city.FoodGrowthPerTurn();
				if (city.location.continent != starts[city.owner]) {
					overseas++;
					if (surplus < 0) overseasHunger++;
					if (active.Any(b => b.allowsWaterTrade)) overseasPorts++;
				}
				bool province = city.rankIndex >= 10 && !city.owner.government.transitionType;
				if (city.SizeLevel() == 3) {
					metroTurns++;
					if (surplus < 0) metroHunger++;
					if (city.foodStored + surplus < 0 && city.residents.Count > 1) metroRisk++;
				}
				if (surplus < 0) {
					hunger++;
					if (city.foodStored + surplus < 0 && city.residents.Count > 1) atRisk++;
					if (city.residents.Any(r => r.citizenType.Luxuries > 0)) withEntertainers++;
					// Upper bound ignoring moods, without taking a neighbour's workers.
					var radius = city.GetWorkableTiles();
					var available = radius.Where(t => t.personWorkingTile == null || t.personWorkingTile.city == city).ToList();
					var fields = available.Select(t => t.FoodYield(city).yield).OrderDescending().ToArray();
					int needed = city.FoodConsumedPerTurn() - city.location.FoodYield(city).yield;
					int workers = city.residents.Count - city.ResisterCount();
					if (fields.Take(workers).Sum() < needed) {
						insufficientTiles++;
						if (province) remoteLand++;
						if (city.owner.government.transitionType) anarchy++;
						if (sizes.TryGetValue(city.id, out int size) && city.residents.Count > size) afterGrowth++;
						// Independent upper bounds. Neither assumes a neighbour
						// can spare a field or a worker can reach it immediately.
						if (radius.Select(t => t.FoodYield(city).yield).OrderDescending().Take(workers).Sum() >= needed)
							shared++;
						if (available.Select(t => t.CanBeIrrigated(irrigation, city.owner)
							? t.PreviewImprovement(irrigation).FoodYield(city).yield : t.FoodYield(city).yield)
							.OrderDescending().Take(workers).Sum() >= needed)
							water++;
					} else if (fields.Take(city.residents.Count(r => r.tileWorked != Tile.NONE)).Sum() < needed) {
						shortOnWorkers++;
						if (!city.residents.Any(r => r.citizenType.Luxuries > 0)) withoutEntertainers++;
					}
				}
				sizes[city.id] = city.residents.Count;
				if (city.isInCivilDisorder) disorder++;
				if (city.itemBeingProduced is Inflow) wealth++;
				population += city.residents.Count;
				var shields = city.CurrentProductionYield();
				var commerce = city.CurrentCommerceYield();
				production += shields.useful;
				research += commerce.beakers;
				lostShields += shields.corrupt;
				lostCommerce += commerce.corrupted;
				if (province) {
					remote++;
					if (surplus < 0) remoteHunger++;
					remoteProduction += shields.useful;
					remoteWaste += shields.corrupt;
					remoteCorruption += commerce.corrupted;
				}
				if (seen.TryGetValue(city.id, out Player previous)) {
					if (previous != city.owner) ++changes;
				} else {
					if (city.location.continent != starts[city.owner]) ++colonies[city.owner];
					if (landed.GetValueOrDefault(city.location) == city.owner) ++settlements;
				}
				seen[city.id] = city.owner;
			}
			landed.Clear();
			foreach (var unit in game.mapUnits.Where(u => u.settlementTarget != null)) {
				Assert.True(unit.unitType.isSettler);
				if (unit.IsLoaded()) {
					Assert.Contains(unit.location.unitsOnTile, u => unit.IsLoadedIn(u) && u.owner == unit.owner);
				} else {
					Assert.Same(unit.settlementTarget, unit.location);
					landed.Add(unit.location, unit.owner);
				}
			}
			if (turn % 50 == 0)
				output.WriteLine($"Turn {turn}: {players.Count(p => !p.defeated)} surviving, {game.cities.Count} cities, "
					+ $"{game.mapUnits.Count} units, {settlements} cities after landing, "
					+ $"{colonies.Values.Sum()} new cities off starting continents, {changes} ownership changes");
			if (full && game.gameOver)
				break;
		}
		if (full)
			Assert.NotNull(game.winner);
		output.WriteLine($"Fleet snapshots: {convoys} military transport turns, {escorted} with warships, {armedTransportCover} with spare armed transports, "
			+ $"{militaryLandings} troops observed going ashore outside friendly cities, {portPressure} warship turns off enemy cities");
		output.WriteLine($"Convoy coverage: {grouped} in multi-transport groups, {noEscortHull} without an escort hull, "
			+ $"{distantCover} with only distant cover, {nearbyCover} with nearby cover off station");
		output.WriteLine($"Diplomacy: {declarations} wars, {peaceTreaties} peace treaties, {alliances.Count} military alliances, "
			+ $"{defensivePacts.Count} mutual protection pacts (turn snapshots)");
		output.WriteLine($"Against a leading ship at signing: {launchAlliances} alliances, {launchEmbargoes} embargoes");
		output.WriteLine($"Air cover: {patrolTurns} fighter patrol turns, {deckTurns} loaded carrier turns at sea, "
			+ $"{peakArsenal} peak nuclear weapons, {players.Count(p => p.usedNuclearWeapons)} powers used nuclear weapons");
		output.WriteLine($"Carriers: {eligiblePorts} eligible port turns at war, {distantFronts} wanted, "
			+ $"{carrierOrders} turns under construction, {carrierTurns} in service, "
			+ $"{screenedDecks} loaded turns with warship, {inStrikeRange} in bomber range of enemy cities");
		output.WriteLine($"Trade: {deliveries.Count(d => d.Item3 == DealSubType.ResourcePerTurn)} strategic deliveries, "
			+ $"{deliveries.Count(d => d.Item3 == DealSubType.LuxuryPerTurn)} luxury deliveries, {embargoes.Count} embargoes (turn snapshots)");
		foreach (var (goal, count) in goals)
			output.WriteLine($"Goal {goal}: {count} observations (every ten turns)");
		output.WriteLine($"Final turn {game.turn}: {game.cities.Count(c => c.ProductionMultiplier() > 1)} industrial cities, "
			+ $"{game.mapUnits.Count(u => ModernizationAI.Fighter(u.unitType))} fighters, "
			+ $"{game.mapUnits.Count(u => ModernizationAI.Bomber(u.unitType))} bombers, "
			+ $"{game.mapUnits.Count(u => ModernizationAI.MobileAssault(u.unitType))} mobile assault units, "
			+ $"{players.Max(p => SpaceRace.PartsBuilt(p, game))} parts on leading ship");
		output.WriteLine($"Economy: {cityTurns} city turns, {hunger} food deficits, {disorder} riots, {wealth} inflows, "
			+ $"{population} residents, {production} useful shields, {research} beakers (summed across snapshots)");
		output.WriteLine($"Industry: {factories} city turns with production buildings, {powered} with working plants, "
			+ $"{dirtyTurns} polluted tile turns, {cleaned} observed removals");
		output.WriteLine($"Recovery: {peaceDeficits}/{peaceTurns} deficits in first ten peace turns, "
			+ $"{peaceSupport} support, {peaceStalls}/{peaceResearch} stalled research turns, {peaceBeakers} beakers");
		output.WriteLine($"Capitals: {lostCapitals} lost, {exposedDeficits}/{exposedTurns} deficits over the first ten settlements, {exposedDebt} unpaid gold");
		output.WriteLine($"Granaries: {delivered}/{stockpiles} planned harvests increased food stores, {sharedHarvests} shared fields, {heldGrowth} growth holds in anarchy");
		output.WriteLine($"Reserves: {adoptionCuts} duplicate guards retired after anarchy, {emergencyCuts} before an unpaid bill");
		output.WriteLine($"Adoption: {restartDeficits}/{restartBills} deficits, {restartDebt} unpaid gold, "
			+ $"{restartStalls}/{restartResearch} stalled research turns in first ten turns after anarchy");
		output.WriteLine($"Anarchy: {transitionDeficits}/{transitionBills} deficits");
		output.WriteLine($"Payments: {deficits}/{payments} deficits, {shortfall} unpaid gold, "
			+ $"{luxuryRates} luxury slider steps, {paidSupport} support (all turns with cities)");
		foreach (var (government, totals) in governments)
			output.WriteLine($"Government {government.name}: {totals.deficits}/{totals.turns} deficits, "
				+ $"{totals.support} support, {totals.research} beakers at settlement");
		output.WriteLine($"Budget: {insolvent}/{budgets} at risk, {stalled}/{researching} with no beakers, "
			+ $"{support} support, {maintenance} maintenance, {outputValue} allocated output, {corruption} corrupted (every ten turns)");
		output.WriteLine($"Overseas: {overseas} city turns, {overseasHunger} food deficits, {overseasPorts} with water trade");
		output.WriteLine($"Continuity: {starvation} citizens lost to starvation across all cities, "
			+ $"{noScience}/{scienceTurns} research turns without beakers outside anarchy");
		output.WriteLine($"Transitions: {transitions} completed, {restored} restored the previous government, "
			+ $"{restoredLosses} citizens lost to starvation during those reversals");
		output.WriteLine($"Reconstruction: {repairs} priority road repairs, {recoveryFarms} spare farms started, {harvestHelpers} harvest helpers");
		output.WriteLine($"Conquest: {conquests} captures, {recentLosses} starvation losses in first ten harvests, "
			+ $"{firstHarvest} in the first harvest, {resisting} with resisters, {onReturn} on quelling, "
			+ $"{afterReturn} one to three harvests later (overlapping groups)");
		output.WriteLine($"Relief: {fieldRelief} field transfers under siege, {evacuations} stranded troops embarked, {returned} returned to port");
		output.WriteLine($"Vulnerable empires: {smallEmpireLosses} starvation losses with up to three cities");
		Assert.Equal(recentLosses, shortOfLand + specialistsNeeded + spareFields);
		output.WriteLine($"Post-conquest losses by food ceiling: {shortOfLand} insufficient land, "
			+ $"{specialistsNeeded} need more workers, {spareFields} possible with current workers. Reserve assignments: {occupationReserves}");
		output.WriteLine($"Harvest: {anarchyLosses} losses during anarchy, {rescued} deficits covered just before settlement, "
			+ $"{paired} by paired assignments, {trios} by three specialists, {sharedRescues} on released fields, "
			+ $"{sharedJobs} by swapping jobs between towns (overlapping groups)");
		output.WriteLine($"Emergency budgets: {emergencySales} sales, {fundedHarvests} harvests funded, {divertedScience} using one research step");
		output.WriteLine($"Metropolises: {metroTurns} city turns, {metroHunger} food deficits, {metroRisk} without reserves");
		output.WriteLine($"Shortages: {atRisk} without reserves, {insufficientTiles} without enough farmland, "
			+ $"{withEntertainers} with entertainers (overlapping groups)");
		output.WriteLine($"Losses: {lostShields} shields, {lostCommerce} commerce (all city turns, including anarchy and disorder)");
		output.WriteLine($"Food capacity: {insufficientTiles} short on land, {shortOnWorkers} short on workers "
			+ $"({withoutEntertainers} without entertainers), {hunger - insufficientTiles - shortOnWorkers} other deficits");
		output.WriteLine($"Land shortages: {anarchy} during anarchy, {afterGrowth} on growth, "
			+ $"{shared} covered with shared fields, {water} with direct irrigation (overlapping groups)");
		output.WriteLine($"Provinces: {remote} city turns, {remoteHunger} food deficits, {remoteLand} short on land, "
			+ $"{remoteProduction} useful shields, {remoteWaste} wasted, {remoteCorruption} lost commerce (rank >= 10 outside anarchy)");
		output.WriteLine($"Infrastructure: {connected}/{towns} towns linked to capital on same landmass, "
			+ $"{linked}/{sources} owned sources in trade networks, {irrigated} worked irrigated tiles (every ten turns)");
		foreach (var p in players)
			output.WriteLine($"{p.civilization.name}: {p.cities.Count} cities, {colonies[p]} founded abroad, {p.gold} gold, {p.knownTechs.Count} techs, {p.units.Count} units");
		output.WriteLine($"Winner: {game.winner?.civilization.name ?? "none"}");
		foreach (var p in players.Where(p => p.cities.Count > 0 && p.EraIndex() >= 3)) {
			var missing = SpaceRace.Parts(game).Where(b => !SpaceRace.HasPart(p, b)).Select(b =>
				$"{b.name} ({(!p.HasRequiredTechnology(b) ? b.requiredTech.Name : p.IsProducing(b) ? "building"
					: string.Join("+", b.requiredResources.Where(r => !game.GetTradeNetwork().CapitalHasAccess(p, r)).Select(r => r.Key)))})");
			output.WriteLine($"Outstanding for {p.civilization.name}: {string.Join(", ", missing)}");
		}
	}
}
