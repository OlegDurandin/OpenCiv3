using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using C7Engine;
using C7GameData;
using EngineTests.Utils;
using Xunit;

namespace EngineTests.GameData;

// Optional, read-only comparison against a local collection of Conquests SAVs.
// Does not write save paths, city names or player names to the report.
public class ConquestsSnapshotTest(SaveGameFixture fixture) : IClassFixture<SaveGameFixture> {
	// Compare the transport modes without changing the running trade network.
	private static HashSet<Tile> RoadAccess(Player player, Tile start) {
		var reached = new HashSet<Tile> { start };
		var queue = new Queue<Tile>();
		queue.Enqueue(start);
		while (queue.TryDequeue(out var here)) {
			foreach (Tile next in here.neighbors.Values) {
				if (!Tile.IsTileValid(next) || next.IsWater() || !next.IsRoaded()) continue;
				var owner = next.OwningPlayer();
				if (owner != null && owner != player && PlayerRelationship.AtWar(owner, player)) continue;
				if (reached.Add(next)) queue.Enqueue(next);
			}
		}
		return reached;
	}

	// Recalculate the same cities with GAME instead of LEAD difficulty.
	// Restore the player's rates before computing any other comparisons.
	private static Dictionary<City, (int gold, int waste)> GlobalLosses(Player player, C7GameData.GameData game) {
		int? saved = player.corruptionDifficultyIndex;
		try {
			player.corruptionDifficultyIndex = -1;
			player.DoCorruptionCalculations(game);
			return player.cities.ToDictionary(c => c, c =>
				(c.CurrentCommerceYieldRaw().corrupted, c.CurrentProductionYield().corrupt));
		} finally {
			player.corruptionDifficultyIndex = saved;
			player.DoCorruptionCalculations(game);
		}
	}

	// A different tie break can only help if both cities still have the
	// right losses after exchanging ranks. Probe a pair without changing
	// the saved order, worked tiles, trade network or palace locations.
	private static (int gold, int waste) ProbeLosses(City city, C7GameData.GameData game, int rank, bool celebrate) {
		int currentRank = city.rankIndex;
		bool currentCelebration = city.celebratingWeLoveTheKingDay;
		try {
			city.rankIndex = rank;
			city.celebratingWeLoveTheKingDay = celebrate;
			city.CalculateCorruption(game);
			return (city.CurrentCommerceYieldRaw().corrupted, city.CurrentProductionYield().corrupt);
		} finally {
			city.rankIndex = currentRank;
			city.celebratingWeLoveTheKingDay = currentCelebration;
			city.CalculateCorruption(game);
		}
	}

	// Rebuild the support bill from raw units, residents and rules, independent
	// of imported player lists. This is a rules check, not a recorded debit.
	private static int SupportFromSave(QueryCiv3.SavData raw, int slot, bool human) {
		var leader = raw.Lead[slot];
		var government = raw.Bic.Govt[leader.Government];
		if (government.FreeUnits == -1) return 0;
		var difficulty = raw.Bic.Diff[raw.Game.DifficultyID];
		var rules = raw.Bic.Rule[0];
		int paid = raw.Unit.Count(u => u.OwnerID == slot && u.Nationality == leader.RaceID
			&& raw.Bic.Prto[u.UnitType].RequireSupport != 0);
		paid -= government.FreeUnits;
		if (!human) paid -= difficulty.AdditionalFreeSupport;
		for (int i = 0; i < raw.City.Length; i++) {
			if (raw.City[i].Owner != slot) continue;
			int size = raw.CityCtzn[i].Length;
			paid -= size <= rules.MaximumLevel1CitySize ? government.FreeUnitsPerTown
				: size <= rules.MaximumLevel2CitySize ? government.FreeUnitsPerCity : government.FreeUnitsPerMetropolis;
			if (!human) paid -= difficulty.UnitSupportBonusForEachSettlement;
		}
		return Math.Max(0, paid) * government.UnitCost;
	}

	[SkippableFact]
	public void CompareStoredYieldsAndHistory() {
		string output = Environment.GetEnvironmentVariable("OC3_SNAPSHOT_LOG");
		Skip.If(string.IsNullOrWhiteSpace(output), "Set OC3_SNAPSHOT_LOG to a new TSV file.");
		string folder = Environment.GetEnvironmentVariable("OC3_SAVES")
			?? Path.Combine(QueryCiv3.Civ3Location.GetCiv3Path(), "Conquests", "Saves");
		using var log = new StreamWriter(File.Open(output, FileMode.CreateNew, FileAccess.Write));
		log.WriteLine("file turn owner x y rank distance connected gov grossGold gold calcGold grossShields waste calcWaste mood calcMood maintenance calcMaintenance corruption optimal power calcPower cities techs treasury strength population tiles units baseG baseS percent police lux loadedMood capital wltkd slot first palace center route capRoute human mapOCN difficultyOCN reducers centers wasteRate nominalMaintenance chargesUpkeep transition roadAccess globalGold globalWaste tourist netGold science calcScience taxes calcTaxes luxGold calcLuxGold supportFromRules calcSupport rankPeers rankSwapMatch celebrationMatch celebrationRegression".Replace(' ', '\t'));
		int number = 0;
		var rules = QueryCiv3.Util.ReadFile(PathUtils.defaultBicPath);
		foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
				.Where(f => f.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal)) {
			number++;
			var raw = new QueryCiv3.SavData(QueryCiv3.Util.ReadFile(file), rules);
			var save = ImportCiv3.ImportSav(file, PathUtils.defaultBicPath, _ => PathUtils.defaultPediaIconsPath,
				_ => PathUtils.defaultCivilopediaTextPath);
			var game = save.ToGameData(fixture.behaviors);
			EngineStorage.InitializeGameDataForTests(game);
			game.onGameCreation();
			foreach (var p in game.players.Where(p => p.cities.Count > 0)) {
				int estimate = Demographics.Power(p);
				int power = game.history?.GetValueOrDefault(p.id.ToString())?.LastOrDefault()?.Power ?? 0;
				int tiles = game.map.tiles.Count(t => t.OwningPlayer() == p);
				var capital = p.cities.FirstOrDefault(k => k.IsCapital());
				var global = GlobalLosses(p, game);
				int? supportFromRules = null;
				int support = p.TotalUnitsAllowedUnitsAndSupportCostRaw().Item3;
				var origin = (capital ?? p.cities[0]).location;
				var roads = RoadAccess(p, origin);
				var byDistance = p.cities.ToLookup(c => c.location.RankDistanceTo(origin));
				foreach (var c in p.cities) {
					var t = c.location;
					int index = Array.FindIndex(raw.City, a => a.X == t.XCoordinate && a.Y == t.YCoordinate);
					Assert.True(index >= 0);
					var r = raw.City[index];
					supportFromRules ??= SupportFromSave(raw, r.Owner, p.isHuman);
					var prod = c.CurrentProductionYield();
					int Route(Tile a) => raw.Tile[game.map.tiles.IndexOf(a)].TradeGroup(r.Owner);
					// CITY's luxury allocation excludes the happiness of specialists.
					var v = c.CurrentCommerceYieldRaw();
					string Faces() => string.Join(",", Enumerable.Range(0, 3).Select(i => c.residents.Count(x => x.IsLaborer && (int)x.mood == i)));
					string loaded = Faces();
					c.RecalculateCitizenMoods(game);
					var moods = Enumerable.Range(0, 3);
					var expected = string.Join(",", moods.Select(i => raw.CityCtzn[index].Count(x => x.Type == i)));
					var actual = Faces();
					Assert.Equal(expected, loaded);
					int shields = t.ProductionYield(c, c.itemBeingProduced).yield + c.residents.Where(x => x.tileWorked != Tile.NONE)
						.Sum(x => x.tileWorked.ProductionYield(c, c.itemBeingProduced).yield);
					var peers = byDistance[t.RankDistanceTo(origin)];
					bool swapMatch = false;
					var stored = (r.CorruptGoldPerTurn, r.CorruptShieldsPerTurn);
					bool mismatch = stored != (v.corrupted, prod.corrupt);
					bool celebrationMatch = false, celebrationRegression = false;
					if (mismatch || c.celebratingWeLoveTheKingDay) {
						var toggled = ProbeLosses(c, game, c.rankIndex, !c.celebratingWeLoveTheKingDay);
						celebrationMatch = mismatch && toggled == stored;
						celebrationRegression = !mismatch && toggled != stored;
					}
					if (mismatch) {
						foreach (var peer in peers) {
							if (peer == c || ProbeLosses(c, game, peer.rankIndex, c.celebratingWeLoveTheKingDay) != stored)
								continue;
							var other = raw.City.First(a => a.X == peer.location.XCoordinate && a.Y == peer.location.YCoordinate);
							if (ProbeLosses(peer, game, c.rankIndex, peer.celebratingWeLoveTheKingDay)
									== (other.CorruptGoldPerTurn, other.CorruptShieldsPerTurn)) {
								swapMatch = true;
								break;
							}
						}
					}
					if (mismatch || c.celebratingWeLoveTheKingDay)
						Assert.Equal((v.corrupted, prod.corrupt), (c.CurrentCommerceYieldRaw().corrupted, c.CurrentProductionYield().corrupt));
					log.WriteLine(string.Join("\t", new object[] { number, game.turn, r.Owner, r.X, r.Y, c.rankIndex,
						p.citiesWithCorruptionWonders.Select(k => k.location.RankDistanceTo(t)).DefaultIfEmpty(-1).Min(), game.GetTradeNetwork().ConnectedToCapital(p, c),
						p.government.corruptionType, r.CommercePerTurn, r.CorruptGoldPerTurn, v.corrupted, r.ShieldsPerTurn,
						r.CorruptShieldsPerTurn, prod.corrupt, expected, actual, r.MaintenanceGPT, c.MaintenanceCostsRaw(),
						c.corruption, p.GetAdjustedOptimalCityNumber(game), power, estimate, p.cities.Count,
						p.knownTechs.Count, p.gold, p.CalculateMilitaryStrength(), p.cities.Sum(x => x.residents.Count), tiles, p.units.Count,
						c.TileCommerce(p.government), shields, p.PersonalDifficulty(game).CorruptionPercentage,
						c.PoliceReduction(), c.GetLuxuries(game).Count, loaded, c.IsCapital(), c.celebratingWeLoveTheKingDay,
						r.ID, index == Array.FindIndex(raw.City, a => a.Owner == r.Owner),
						c.ActiveBuildings().Any(b => b.isCenterOfEmpire), t.CommerceYield(c).yield, Route(t), capital == null ? -2 : Route(capital.location),
						p.isHuman, game.map.optimalNumberOfCities, p.PersonalDifficulty(game).PercentageOfOptimalCities,
						c.ActiveBuildings().Count(b => b.reducesCorruption), p.citiesWithCorruptionWonders.Count, c.waste,
						c.NominalMaintenance(p.government), p.government.ChargesBuildingUpkeep, p.government.transitionType, roads.Contains(t),
						global[c].gold, global[c].waste, WonderEffects.TouristCommerce(c),
						r.UncorruptGoldPerTurn, r.ScienceGoldPerTurn, v.beakers, r.TreasuryGoldPerTurn, v.taxes,
						r.LuxuryGoldPerTurn, v.happiness - c.residents.Sum(x => x.citizenType.Luxuries),
						supportFromRules, support, peers.Count() - 1, swapMatch, celebrationMatch, celebrationRegression }
						.Select(value => Convert.ToString(value, CultureInfo.InvariantCulture))));
				}
			}
		}
		Assert.True(number > 0);
	}
}
