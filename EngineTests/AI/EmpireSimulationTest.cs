using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.AI;

public class EmpireSimulationTest {
	// Set OC3_EMPIRE_CSV to a fresh output path to opt into a long AI match.
	[SkippableFact]
	public async Task ObserveEmpire() {
		string output = Environment.GetEnvironmentVariable("OC3_EMPIRE_CSV");
		Skip.If(string.IsNullOrEmpty(output), "Set OC3_EMPIRE_CSV for a 300-turn AI simulation.");
		int seed = int.Parse(Environment.GetEnvironmentVariable("OC3_SEED") ?? "123456");
		var land = Enum.Parse<WorldCharacteristics.Landform>(Environment.GetEnvironmentVariable("OC3_LAND") ?? "Pangaea");
		using var fixture = new SaveGameFixture();
		var save = SaveGameFixture.LoadSave(new("civ3"), land, 60, 4, seed);
		var game = save.ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		var controller = game.players.Single(p => p.isHuman);
		var previous = EngineStorage.uiControllerID;
		bool animations = EngineStorage.animationsEnabled;
		using var csv = new StreamWriter(File.Open(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
		var rail = game.Terraforms.First(t => t.Improvement?.key == Tile.TileOverlays.RAILROAD);
		csv.WriteLine("turn,civ,cities,pop,techs,land,gold,income,support,beakers,continents,roads,rails,eligible,linked,overseas,supplied,harbors,railTech,railInputs,railCrews,industrial,industrialLinked,scienceRate,luxuryRate,usableTrade,corruption,maintenance,specialistScience,metropolises,hungry,atRisk");
		try {
			EngineStorage.animationsEnabled = false;
			EngineStorage.uiControllerID = controller.id;
			controller.isHuman = false;
			TurnHandling.OnBeginTurn();
			TurnHandling.InitTurnData();
			await TurnHandling.AdvanceTurn();
			while (game.turn < 300) {
				int before = game.turn;
				TurnHandling.OnEndTurn(controller);
				controller.hasPlayedThisTurn = true;
				await TurnHandling.AdvanceTurn();
				EngineStorage.messagesToUI.Clear();
				Assert.Equal(before + 1, game.turn);
				if (game.turn % 25 != 0) continue;
				foreach (var p in game.players.Where(p => !p.isBarbarians && p.isIncludedInGame)) {
					var tiles = game.map.tiles.Where(t => t.IsLand() && t.OwningPlayer() == p).ToList();
					var flows = p.AggregateFlows();
					var capital = p.cities.FirstOrDefault(c => c.IsCapital());
					var towns = p.cities.Where(c => c != capital && c.location.continent == capital?.location.continent).ToList();
					var colonies = p.cities.Where(c => capital != null && c.location.continent != capital.location.continent).ToList();
					var connected = new HashSet<Tile>();
					var queue = new Queue<Tile>();
					if (capital != null) {
						connected.Add(capital.location);
						queue.Enqueue(capital.location);
					}
					while (queue.TryDequeue(out var tile))
						foreach (var next in tile.neighbors.Values)
							if (Tile.IsTileValid(next) && next.OwningPlayer() == p && (next.HasRailroad() || next.HasCity())
									&& connected.Add(next))
								queue.Enqueue(next);
					var industrial = towns.Where(DomesticAI.IsIndustrialCenter).ToList();
					bool hasInputs = capital != null && rail.RequiredResources.All(
						r => game.GetTradeNetwork().HasTradeAccess(capital.location, p, r));
					int crews = p.units.Count(u => !u.IsLoaded() && u.location.continent == capital?.location.continent
						&& u.unitType.terraformActions.Contains(rail));
					csv.WriteLine(string.Join(",", game.turn, p.civilization.name, p.cities.Count,
						p.cities.Sum(c => c.residents.Count), p.knownTechs.Count, tiles.Count, p.gold,
						flows.Netflows(), flows.unitSupport, flows.beakers, p.cities.Select(c => c.location.continent).Distinct().Count(),
						tiles.Count(t => t.IsRoaded()), tiles.Count(t => t.HasRailroad()), towns.Count,
						towns.Count(c => connected.Contains(c.location)), colonies.Count,
						colonies.Count(c => game.GetTradeNetwork().ConnectedToCapital(p, c)),
						p.cities.Count(c => c.ActiveBuildings().Any(b => b.allowsWaterTrade)),
						p.HasTech(rail.RequiredTech) ? 1 : 0, hasInputs ? 1 : 0, crews,
						industrial.Count, industrial.Count(c => connected.Contains(c.location)),
						p.scienceRate, p.luxuryRate, p.cities.Sum(c => c.UsefulTileCommerce()), flows.corrupted,
						flows.maintenance, p.cities.Sum(c => c.residents.Sum(r => r.citizenType.Research)),
						p.cities.Count(c => c.SizeLevel() == 3), p.cities.Count(c => c.FoodGrowthPerTurn() < 0),
						p.cities.Count(c => c.residents.Count > 1 && c.foodStored + c.FoodGrowthPerTurn() < 0)));
				}
			}
		} finally {
			EngineStorage.messagesToUI.Clear();
			EngineStorage.uiControllerID = previous;
			EngineStorage.animationsEnabled = animations;
		}
	}
}
