using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using Sav = QueryCiv3.SavData;
using UnitOrder = QueryCiv3.Sav.UnitOrder;
using World = C7GameData.GameData;

namespace EngineTests.GameData;

public partial class ConquestsSnapshotTest {
	[SkippableTheory]
	[InlineData("A")]
	[InlineData("B")]
	[InlineData("C")]
	[InlineData("D")]
	[InlineData("E")]
	[InlineData("F")]
	[InlineData("Middle Ages")]
	public void AllLeadersCityAccounts(string id) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string folder = Path.Combine(Environment.GetEnvironmentVariable("OC3_TEST_DATA") ?? PathUtils.getDataPath(""), "saves");
		string path = id == "Middle Ages"
			? Path.Combine(folder, "unit-availability", "Middle Ages Scenario Abbasids, 843 AD.SAV")
			: Path.Combine(folder, "multi-turn-deals", $"MultiTurnDeal_Save_{id}.SAV");
		Skip.IfNot(File.Exists(path), "Needs the local scenario save.");
		var raw = new Sav(QueryCiv3.Util.ReadFile(path), QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath));
		var saved = ImportCiv3.ImportSav(raw, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		World Open(SaveGame snapshot) {
			var world = snapshot.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(world);
			world.onGameCreation();
			return world;
		}
		void Check(World game) {
			Assert.Equal(raw.City.Length, game.cities.Count);
			// The same Naval Academy one turn apart (CITY, building 24).
			if (id is "E" or "F") {
				var (city, academy) = game.cities.SelectMany(c => c.constructed_buildings, (c, cb) => (c, cb.building))
					.Single(x => x.building.name == "Naval Academy");
				Assert.Equal(id == "E" ? 0 : 1, city.unitProductionTurns.GetValueOrDefault(academy));
			}
			var powers = new Demographics.PowerTable(game);
			foreach (var group in raw.City.GroupBy(r => r.Owner)) {
				var first = group.First();
				var leader = game.map.tileAt(first.X, first.Y).cityAtTile.owner;
				var recorded = raw.Lead[group.Key];
				Assert.Equal(recorded.AdvanceCount, leader.knownTechs.Count);
				if (recorded.Power > 0) {
					var last = game.history[leader.id.ToString()].Last();
					Assert.Equal(recorded.Power, last.Power);
					// A change in VP signals activity since the history sample.
					// Exercise that case separately by replaying the advance.
					if (!raw.Game.VictoryLocations || recorded.VictoryPoints == last.VP)
						Assert.Equal(recorded.Power, powers.For(leader));
				}
				Assert.Equal(SupportFromSave(raw, group.Key, leader.isHuman), leader.TotalUnitsAllowedUnitsAndSupportCostRaw().Item3);
				int billed = raw.Bic.Govt[recorded.Government].RequiresMaintenance != 0 ? group.Sum(r => r.MaintenanceGPT) : 0;
				Assert.Equal(billed, leader.AggregateFlows().maintenance);
				foreach (var record in group) {
					var city = game.map.tileAt(record.X, record.Y).cityAtTile;
					var production = city.CurrentProductionYield();
					var commerce = city.CurrentCommerceYieldRaw();
					Assert.Equal(record.MaintenanceGPT, city.NominalMaintenance(leader.government));
					Assert.Equal((record.CorruptGoldPerTurn, record.CorruptShieldsPerTurn, record.ShieldsPerTurn - record.CorruptShieldsPerTurn),
						(commerce.corrupted, production.corrupt, production.useful));
					Assert.Equal((record.TreasuryGoldPerTurn, record.ScienceGoldPerTurn, record.LuxuryGoldPerTurn),
						(commerce.taxes, commerce.beakers, commerce.happiness - city.residents.Sum(x => x.citizenType.Luxuries)));
					Assert.Equal((record.FoodPerTurn, record.FoodPerTurnForPopulation, record.ExcessFoodPerTurn, record.CulturePerTurn),
						(city.CurrentFoodYield(), city.FoodConsumedPerTurn(), city.FoodGrowthPerTurn(), city.GetCulturePerTurn()));
				}
			}
		}
		var game = Open(saved);
		Check(game);
		if (game.turn == 0) {
			game = Open(SaveGame.FromGameData(game).Clone());
			Check(game);
			game.InvalidateCachedTradeNetwork();
			Assert.All(game.players, p => Assert.Null(p.openingTradeWaters));
			Assert.False(game.GetTradeNetwork().UsesOpeningWaters);
		}
		if (id == "F") {
			var inTransition = game.players.Single(p => p.cities.Count > 0 && p.government.transitionType);
			Assert.True(inTransition.cities.Sum(c => c.NominalMaintenance(inTransition.government)) > 0);
			var budget = inTransition.AggregateFlows();
			Assert.Equal(0, budget.maintenance);
			Assert.Equal(0, budget.unitSupport);
			int expected = inTransition.gold + budget.Netflows();
			inTransition.DoPerTurnFinanceUpdates(game);
			Assert.Equal(expected, inTransition.gold);
		}
	}

	private static Sav[] ReadTradeSaves(params string[] ids) {
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests(), "No Civ3 install found.");
		string folder = Path.Combine(Environment.GetEnvironmentVariable("OC3_TEST_DATA") ?? PathUtils.getDataPath(""),
			"saves", "multi-turn-deals");
		var rules = QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath);
		return ids.Select(id => {
			string path = Path.Combine(folder, $"MultiTurnDeal_Save_{id}.SAV");
			Skip.IfNot(File.Exists(path), $"Needs local trade save {id}.");
			return new Sav(QueryCiv3.Util.ReadFile(path), rules);
		}).ToArray();
	}

	// A shared map seed doesn't identify a playthrough. An exact history
	// prefix only establishes agreement up to the last shared sample.
	private static int SharedHistoryLength(Sav a, Sav b) {
		if (a.Wrld.WorldSeed != b.Wrld.WorldSeed) return 0;
		int i = 0;
		while (i < Math.Min(a.HistTurn.Length, b.HistTurn.Length)
				&& a.HistTurn[i].Equals(b.HistTurn[i])
				&& a.TurnCiv[i].SequenceEqual(b.TurnCiv[i])
				&& a.TurnPower[i].SequenceEqual(b.TurnPower[i])
				&& a.TurnScore[i].SequenceEqual(b.TurnScore[i])
				&& a.TurnCulture[i].SequenceEqual(b.TurnCulture[i])
				&& (a.TurnVP[i] ?? []).SequenceEqual(b.TurnVP[i] ?? []))
			i++;
		return i;
	}

	[SkippableFact]
	public void TradeSavesDivergeBeforeSettlement() {
		var saves = ReadTradeSaves("B", "C", "D");
		var (b, c, d) = (saves[0], saves[1], saves[2]);
		Assert.Equal(b.Game.TurnNumber, d.Game.TurnNumber);
		int split = SharedHistoryLength(b, c);
		Assert.Equal(98, b.HistTurn[split].TurnNumber);
		Assert.Equal(d.HistTurn.Length, SharedHistoryLength(d, c));
		Assert.Equal(b.TurnCiv[split], c.TurnCiv[split]);
		var changed = Enumerable.Range(0, b.TurnCiv[split].Length)
			.Where(i => b.TurnPower[split][i] != c.TurnPower[split][i]);
		Assert.Equal(new[] { 1, 2, 11 }, changed.Select(i => b.TurnCiv[split][i]));
		int third = Array.IndexOf(b.TurnCiv[split], 11);
		Assert.NotEqual(b.TurnScore[split][third], c.TurnScore[split][third]);
		Assert.Equal((779, 776, 786), (b.Lead[1].Gold, d.Lead[1].Gold, c.Lead[1].Gold));

		// Hold city output and unit support fixed, without additional orders.
		// England's research is independent of any proposed gold payment.
		static (int gold, int science) Project(Sav raw, int slot) {
			var leader = raw.Lead[slot];
			var cities = raw.City.Where(city => city.Owner == slot).ToList();
			int income = cities.Sum(city => city.TreasuryGoldPerTurn - city.MaintenanceGPT)
				- SupportFromSave(raw, slot, raw.Game.HumanPlayers[slot]);
			return (leader.Gold + income, leader.Beakers + cities.Sum(city => city.ScienceGoldPerTurn));
		}
		Assert.Equal((789, 86), Project(b, 1));
		Assert.Equal((3, 308), Project(b, 2));
		foreach (int slot in new[] { 1, 2 }) {
			Assert.Equal(d.Lead[slot].Researching, c.Lead[slot].Researching);
			Assert.Equal((c.Lead[slot].Gold, c.Lead[slot].Beakers), Project(d, slot));
		}
	}

	[SkippableFact]
	public void AcquiringComputersChangesLivePowerWithoutRewritingHistory() {
		var saves = ReadTradeSaves("C", "D");
		var (c, d) = (saves[0], saves[1]);
		Assert.Equal(d.HistTurn.Length, SharedHistoryLength(d, c));
		int pos = Array.IndexOf(d.TurnCiv.Last(), 2);
		int priorVP = d.TurnVP.Last()[pos];
		int priorPower = d.TurnPower.Last()[pos];
		Assert.Equal((3435, 1015), (priorVP, priorPower));
		Assert.Equal(priorPower, d.Lead[2].Power);
		int advance = Assert.Single(Enumerable.Range(0, d.KnownTechFlags.Length),
			i => d.KnownTechFlags[i][2] != c.KnownTechFlags[i][2]);
		Assert.True(d.KnownTechFlags[advance][2] && d.KnownTechFlags[advance][1]);
		Assert.Equal("TECH_Computers", d.Bic.Tech[advance].CivilopediaEntry);
		Assert.Equal(d.Game.AdvancementCost * d.Bic.Tech[advance].Cost, d.Lead[2].VictoryPoints - priorVP);

		// Hold D's cash, resources, alliance and units fixed. Rewind only
		// the advance and its VP in memory, then grant it via an actual deal.
		var saved = ImportCiv3.ImportSav(d, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
		World Open(SaveGame snapshot) {
			var world = snapshot.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(world);
			world.onGameCreation();
			return world;
		}
		void Check(World state) {
			var us = state.players[1];
			var partner = state.players[2];
			Assert.Equal((d.Lead[1].Gold, d.Lead[2].Gold), (us.gold, partner.gold));
			Assert.True(Treaties.AlliedAgainst(us, partner, state.players[5]));
			Assert.True(partner.HasTech(state.techs[advance].id));
			Assert.Equal(d.Lead[2].VictoryPoints, partner.victoryPoints);
			Assert.Equal(1025, Demographics.Power(partner));
			var last = state.history[partner.id.ToString()].Last();
			Assert.Equal((priorPower, priorVP), (last.Power, last.VP));
		}
		Check(Open(saved.Clone()));
		Assert.True(saved.Players[2].knownTechs.Remove(saved.Techs[advance].id));
		saved.Players[2].victoryPoints = priorVP;
		var game = Open(saved);
		Assert.Equal(priorPower, Demographics.Power(game.players[2]));
		game.players[1].ExecuteDeal(game, game.players[2], new TradeOffer(),
			new TradeOffer { techs = [game.techs[advance]] });
		Check(game);
		Check(Open(SaveGame.FromGameData(game).Clone()));
	}

	// Compare the human economy only. D and C share history through turn 98
	// but the English technology and military alliance in D are absent in C.
	[SkippableTheory]
	[InlineData("D", "C")]
	[InlineData("E", "F")]
	public async Task TradeSaveCitySettlement(string start, string end) {
		var pair = ReadTradeSaves(start, end);
		await CheckSettlement(pair[0], pair[1]);
	}

	[SkippableFact]
	public async Task ProtectionPactAndBudgetInSeparateTradeBranchB() {
		await CheckSettlement(ReadTradeSaves("B").Single(), null);
	}

	// The raw city records, not the names or dates in the filesystem, are the
	// reference. Require an unambiguous sequence from this particular world.
	[SkippableFact]
	public async Task EarlyCitySettlementThroughSettlerProduction() {
		string folder = Environment.GetEnvironmentVariable("OC3_SAVES");
		Skip.If(Civ3TestData.ShouldSkipCiv3DependentTests() || !Directory.Exists(folder),
			"Set OC3_SAVES to the folder with the turn 26–30 autosaves.");
		var rules = QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath);
		var turns = Saves(folder).Select(path => new Sav(QueryCiv3.Util.ReadFile(path), rules))
			.Where(s => s.Wrld.WorldSeed == 510823633 && s.Game.TurnNumber is >= 26 and <= 30)
			.OrderBy(s => s.Game.TurnNumber).ToList();
		Skip.IfNot(turns.Select(s => s.Game.TurnNumber).SequenceEqual(Enumerable.Range(26, 5)),
			"Needs one original save for each turn 26–30 of the early city fixture.");
		for (int i = 1; i < turns.Count; i++)
			await CheckSettlement(turns[i - 1], turns[i]);
	}

	private async Task CheckSettlement(Sav before, Sav after) {
		Assert.True(before.Game.HumanPlayers[1]);
		if (after != null) {
			Assert.Equal(before.Wrld.WorldSeed, after.Wrld.WorldSeed);
			Assert.Equal(before.Game.TurnNumber + 1, after.Game.TurnNumber);
			Assert.Equal(before.HistTurn.Length, SharedHistoryLength(before, after));
			Assert.True(after.Game.HumanPlayers[1]);
			Assert.Equal(before.Lead[1].RaceID, after.Lead[1].RaceID);
		}
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			World Start(SaveGame save) {
				var world = save.ToGameData(fixture.behaviors);
				EngineStorage.InitializeGameDataForTests(world);
				world.onGameCreation();
				return world;
			}
			var imported = ImportCiv3.ImportSav(before, _ => PathUtils.defaultPediaIconsPath, _ => PathUtils.defaultCivilopediaTextPath);
			// With seed preservation off, importing the same position would
			// otherwise use different AI moves on every test run.
			if (!imported.VictoryConditions.PreserveRandomSeed) {
				imported.VictoryConditions.PreserveRandomSeed = true;
				imported.RandomState = unchecked((uint)before.Game.RandomSeed);
			}
			var game = Start(imported);
			var human = game.players.Single(p => p.isHuman);
			EngineStorage.uiControllerID = human.id;
			CheckEconomy(before, game);
			var originalUnits = before.Unit.Zip(game.mapUnits).Where(x => x.First.OwnerID == 1)
				.ToDictionary(x => x.First.ID, x => (record: x.First, unit: x.Second));
			// Replay the two workers' orders on the early map, including the
			// road trip after the second worker finishes its previous job.
			if (game.turn is >= 27 and <= 29) {
				var worker = originalUnits[game.turn == 29 ? 8 : 1].unit;
				async Task Step(int x, int y) {
					var to = game.map.tileAt(x, y);
					Assert.Contains(to, worker.location.neighbors.Values);
					Assert.True(await worker.Move(worker.location.DirectionTo(to)));
					Assert.Same(to, worker.location);
				}
				if (game.turn == 27) await Step(89, 27);
				if (game.turn == 28) worker.PerformTerraformAction(game.Terraforms[3]);
				if (game.turn == 29) {
					await Step(93, 25);
					await Step(95, 25);
				}
			}

			if (game.turn == 26) {
				// Condition on the observed technology, not a roll of the village
				// reward. These saves do not record the original sequence of rolls.
				var tile = game.map.tileAt(82, 22);
				Assert.True(tile.HasGoodyHut());
				Assert.False(after.Tile[game.map.tiles.IndexOf(tile)].GoodyHut);
				var scout = human.units.Single(u => u.location == game.map.tileAt(80, 24));
				new GoodyHutContext(game, scout, tile).GrantTech(game.techs[1]);
				var partner = game.players[4];
				human.ExecuteDeal(game, partner, new TradeOffer { techs = [game.techs[2]] },
					new TradeOffer { techs = [game.techs[1]], gold = 23 });
				Assert.Equal((64, 58), (human.gold, partner.gold));
				Assert.True(partner.HasTech(game.techs[1].id));
			}
			if (after == null) {
				// Independent experiment on B. No successor save is available.
				var england = game.players[2];
				Assert.False(Treaties.Has(human, england, DealSubType.MutualProtectionPact));
				human.ExecuteDeal(game, england, new TradeOffer { mutualProtection = true }, new TradeOffer());
				Assert.True(Treaties.Has(human, england, DealSubType.MutualProtectionPact));
			}
			int treasury = human.gold + human.CalculateGoldPerTurn();
			if (after != null) Assert.Equal(after.Lead[1].Gold, treasury);
			else Assert.Equal(789, treasury);
			foreach (var unit in human.units.Where(u => u.automationTarget != null).ToList())
				await unit.PerformBusyAction();
			TurnHandling.OnEndTurn(human);
			human.hasPlayedThisTurn = true;
			await FinishTurn();

			// The next human order isn't in the old queue. Check the finished
			// unit before issuing the next order through the usual UI command.
			if (before.Game.TurnNumber is 29 or 98) {
				var order = before.City.Single(r => r.ID == (game.turn == 30 ? 0 : 40));
				var city = game.map.tileAt(order.X, order.Y).cityAtTile;
				string unit = before.Bic.Prto[order.Constructing].Name;
				Assert.Contains(city.location.unitsOnTile, u => u.owner == human && u.unitType.name == unit);
				Assert.Equal(0, city.shieldsStored);
				new MsgChooseProduction(city.id, before.Bic.Prto[game.turn == 30 ? 6 : 121].Name).process();
			}
			Assert.Equal(treasury, human.gold);
			// Compare continuing orders by original UNIT id. A new destination
			// in the next SAV is not evidence of the old order's route.
			void CheckOrders(World world) {
				foreach (var (id, (record, unit)) in originalUnits) {
					bool worker = unit.unitType.isWorker;
					if (!worker && record.Order != UnitOrder.GoTo) continue;
					var next = Assert.Single(after.Unit, u => u.OwnerID == record.OwnerID && u.ID == id);
					if (next.Order == UnitOrder.GoTo && (next.GoToX, next.GoToY) != (record.GoToX, record.GoToY)) continue;
					var actual = world.GetUnit(unit.id);
					Assert.Same(world.map.tileAt(next.X, next.Y), actual.location);
					Assert.Same(next.WorkerJob < 0 ? null : world.Terraforms[next.WorkerJob], actual.WorkerJob);
					Assert.Equal(next.WorkerProgressTowardsJob, actual.WorkerProgressTowardsJob);
					if (next.Order == UnitOrder.GoTo)
						Assert.Same(world.map.tileAt(next.GoToX, next.GoToY), actual.automationTarget);
					else if (record.Order == UnitOrder.GoTo)
						Assert.Null(actual.automationTarget);
				}
			}
			if (after != null) {
				CheckEconomy(after, game);
				CheckOrders(game);
			}
			var loaded = Start(SaveGame.FromGameData(game).Clone());
			if (after != null) {
				CheckEconomy(after, loaded);
				CheckOrders(loaded);
			} else {
				Assert.Equal(treasury, loaded.players[1].gold);
				var partner = loaded.players[2];
				var pact = Assert.Single(loaded.players[1].playerRelationships[partner.id].multiTurnDeals,
					d => d.dealSubType == DealSubType.MutualProtectionPact);
				Assert.Equal(19, pact.TurnsRemaining(loaded.turn));
			}
		} finally {
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
			EngineStorage.messagesToUI.Clear();
		}
	}

	private static void CheckEconomy(Sav raw, World game) {
		var player = game.players.Single(p => p.isHuman);
		var expected = raw.Lead[1];
		Assert.Equal(raw.Game.TurnNumber, game.turn);
		Assert.Equal(expected.Gold, player.gold);
		Assert.Equal((expected.Researching, expected.Beakers, expected.TurnsResearched),
			(game.techs.FindIndex(t => t.id == player.currentlyResearchedTech), player.beakers, player.turnsResearched));
		Assert.Equal((expected.TaxRate, expected.ScienceRate, expected.LuxuryRate),
			(player.taxRate, player.scienceRate, player.luxuryRate));
		foreach (int i in Enumerable.Range(0, raw.KnownTechFlags.Length))
			Assert.Equal(raw.KnownTechFlags[i][1], player.knownTechs.Contains(game.techs[i].id));
		Assert.Equal(raw.City.Count(c => c.Owner == 1), player.cities.Count);
		for (int i = 0; i < raw.City.Length; i++) {
			var r = raw.City[i];
			if (r.Owner != 1) continue;
			var city = game.map.tileAt(r.X, r.Y).cityAtTile;
			Assert.NotNull(city);
			Assert.Same(player, city.owner);
			Assert.Equal((raw.CityCtzn[i].Length, r.TotalFood, r.ShieldsCollected, r.GetCulturePerLeader()[1]),
				(city.residents.Count, city.foodStored, city.shieldsStored, city.GetCulture()));
			Assert.Equal((r.FoodPerTurn, r.FoodPerTurnForPopulation, r.ExcessFoodPerTurn, r.CulturePerTurn),
				(city.CurrentFoodYield(), city.FoodConsumedPerTurn(), city.FoodGrowthPerTurn(), city.GetCulturePerTurn()));
			var commerce = city.CurrentCommerceYieldRaw();
			Assert.Equal((r.ShieldsPerTurn - r.CorruptShieldsPerTurn, r.TreasuryGoldPerTurn, r.ScienceGoldPerTurn, r.MaintenanceGPT),
				(city.CurrentProductionYield().useful, commerce.taxes, commerce.beakers, city.MaintenanceCostsRaw()));
			Assert.Equal(r.ConstructingType == 2 ? raw.Bic.Prto[r.Constructing].Name : raw.Bic.Bldg[r.Constructing].Name,
				city.itemBeingProduced.name);
		}
	}
}
