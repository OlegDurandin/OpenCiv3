using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData;
using C7GameData.Save;
using Serilog;

namespace C7Engine;

public struct SelectedOpponent {
	public const string NONE = "NONE";
	public const string RANDOM = "Random";

	public bool isRandom;
	public bool isNone;
	public string Name;
}

public class GameSetup {
	private static ILogger log = Log.ForContext<GameSetup>();

	public Civilization playerCivilization { get; init; }
	public Difficulty difficulty { get; init; }
	public WorldCharacteristics worldCharacteristics { get; init; }
	public List<SelectedOpponent> opponents { get; init; } = [];
	public VictoryConditions victoryConditions { get; set; }
	public int aggressionOffset { get; init; }

	public static int AggressionFromSettings() {
		string value = C7Settings.GetSettingsValueOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Aggression, "0");
		return int.TryParse(value, out int offset) ? Math.Clamp(offset, -2, 2) : 0;
	}

	ID.Factory ids;

	public void Populate(SaveGame save) {
		save.GameDifficulty = difficulty;
		save.AggressionOffset = Math.Clamp(aggressionOffset, -2, 2);

		save.VictoryConditions = victoryConditions;

		save.WorldCharacteristics = worldCharacteristics;
		MapGeneratorData generatorData = new(save);
		HashSet<(int, int)> coastalStarts = null;

		if (save.Map.tiles.Count == 0) {
			log.Information("Starting map generation");
			var generated = MapGenerator.GenerateMap(generatorData);
			coastalStarts = generated.startingLocations.Where(t => t.NeighborsOcean())
				.Select(t => (t.XCoordinate, t.YCoordinate)).ToHashSet();
			save.Map = new SaveMap(generated);
			save.Seed = generatorData.mapSeed;
			log.Information("Done with map generation");
		}

		if (save.Players.Count == 0) {
			ids = new(save);
			PopulatePlayers(save, generatorData, coastalStarts);
		}
	}

	// Read the opponent selections of the last game from the settings,
	// padded or truncated to the requested count.
	public static List<SelectedOpponent> OpponentsFromSettings(List<Civilization> availableCivilizations, int expectedCount) {
		string raw = C7Settings.GetSettingsValueOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Opponents, "");
		List<SelectedOpponent> opponents = [];

		if (!string.IsNullOrEmpty(raw)) {
			opponents.AddRange(raw.Split('|')
				.Select(n => n.Trim())
				.Where(n => !string.IsNullOrEmpty(n))
				.Select(name => ToSelectedOpponent(name, availableCivilizations)));
		}

		while (opponents.Count < expectedCount) {
			opponents.Add(new SelectedOpponent { isRandom = true });
		}

		return opponents.Take(expectedCount).ToList();
	}

	private static SelectedOpponent ToSelectedOpponent(string name, List<Civilization> availableCivs) {
		if (name == SelectedOpponent.NONE) {
			return new SelectedOpponent { isNone = true };
		}

		if (name == SelectedOpponent.RANDOM || availableCivs.All(c => c.name != name)) {
			return new SelectedOpponent { isRandom = true };
		}

		return new SelectedOpponent { isRandom = false, Name = name };
	}

	public static BarbarianActivity BarbarianActivityFromSettings() {
		return C7Settings.GetTypedSettingOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.BarbarianActivity, BarbarianActivity.Roaming);
	}

	public static WorldCharacteristics.Landform LandformFromSettings() {
		return C7Settings.GetTypedSettingOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Landform, WorldCharacteristics.Landform.Pangaea);
	}

	public static WorldCharacteristics.OceanCoverage OceanCoverageFromSettings() {
		return C7Settings.GetTypedSettingOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.OceanCoverage, WorldCharacteristics.OceanCoverage.Percent_70);
	}

	public static WorldCharacteristics.Age AgeFromSettings() {
		return C7Settings.GetTypedSettingOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Age, WorldCharacteristics.Age.Billion_4);
	}

	public static WorldCharacteristics.Climate ClimateFromSettings() {
		return C7Settings.GetTypedSettingOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Climate, WorldCharacteristics.Climate.Normal);
	}

	public static WorldCharacteristics.Temperature TemperatureFromSettings() {
		return C7Settings.GetTypedSettingOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.Temperature, WorldCharacteristics.Temperature.Temperate);
	}

	public static WorldSize WorldSizeFromSettings(List<WorldSize> availableSizes) {
		string lastWorldSize = C7Settings.GetSettingsValueOrDefault(C7Settings.LastGame.SectionName, C7Settings.LastGame.WorldSize, "");
		return availableSizes.FirstOrDefault(ws =>
				   string.Equals(ws.name, lastWorldSize, StringComparison.OrdinalIgnoreCase))
			   ?? availableSizes.FirstOrDefault(ws => ws.isDefault)
			   ?? WorldSize.Generic();
	}

	private void PopulatePlayers(SaveGame save, MapGeneratorData generatorData, HashSet<(int, int)> coastalStarts) {
		Random rand = new(generatorData.mapSeed + 0x531);

		// Add barbarian
		AddPlayer(save, save.Civilizations.Find(c => c.isBarbarian), generatorData, isHuman: false);

		// Add the human player.
		List<Civilization> playing = [this.playerCivilization];

		// Add the opponents.
		HashSet<string> taken = new();
		taken.Add(this.playerCivilization.name);
		// An earlier random slot must not take a rival picked by name later.
		var reserved = opponents.Where(o => !o.isRandom && !o.isNone).Select(o => o.Name).ToHashSet();

		foreach (SelectedOpponent opponent in opponents) {
			if (opponent.isNone) {
				continue;
			}

			bool isRandom = opponent.isRandom || !save.Civilizations.Any(c => !c.isBarbarian && c.name == opponent.Name);
			string selectedName = opponent.Name;

			if (taken.Contains(opponent.Name)) {
				isRandom = true;
			}

			if (isRandom) {
				bool Available(Civilization c) => !c.isBarbarian && !taken.Contains(c.name) && !reserved.Contains(c.name);
				if (!save.Civilizations.Any(Available)) continue;

				// Keep the seeded sequence of draws for existing all-random games.
				int start = save.Civilizations[0].isBarbarian ? 1 : 0;
				Civilization pick;
				do {
					pick = save.Civilizations[rand.Next(start, save.Civilizations.Count)];
				} while (!Available(pick));
				selectedName = pick.name;
			}
			taken.Add(selectedName);

			Civilization civ = save.Civilizations.Find(x => x.name == selectedName);
			playing.Add(civ);
		}

		if (victoryConditions?.CulturallyLinkedStart == true) LinkStarts(save, playing);
		if (coastalStarts?.Count > 0) PreferCoasts(save.Map.startingLocations, playing, coastalStarts);
		foreach (Civilization civ in playing) AddPlayer(save, civ, generatorData, isHuman: civ == this.playerCivilization);
	}

	// Only permute valid generated starts. Keep authored positions, the
	// generator's spacing and any other seafaring civilization's coast.
	internal static void PreferCoasts(List<SaveTile> starts, List<Civilization> playing, HashSet<(int, int)> coast) {
		bool Coastal(int i) => coast.Contains((starts[i].X, starts[i].Y));
		bool Naval(int i) => i < playing.Count && playing[i].traits.Contains(Civilization.Trait.Seafaring);
		for (int i = 0; i < Math.Min(playing.Count, starts.Count); i++) {
			if (!Naval(i) || Coastal(i)) continue;
			int donor = Enumerable.Range(0, starts.Count).Where(j => Coastal(j) && !Naval(j))
				.OrderBy(j => j >= playing.Count ? 0 : j == 0 ? 3 :
					playing[j].cultureGroupKey == playing[i].cultureGroupKey ? 1 : 2)
				.FirstOrDefault(-1);
			if (donor >= 0)
				(starts[i], starts[donor]) = (starts[donor], starts[i]);
		}
	}

	// "Culturally Linked Start Loc.": civilizations of one culture group start
	// near each other; players found it is a tendency, not a promise
	// (CivFanatics 463472). Firaxis didn't publish the method.
	//
	// Ours: each civilization in turn, the human first, takes the start nearest
	// to a civilization of its culture already placed. The first of a culture
	// takes the start farthest from everyone else, to leave room around it.
	// The human keeps the start the map drew.
	internal static void LinkStarts(SaveGame save, List<Civilization> playing) {
		List<SaveTile> free = save.Map.startingLocations.ToList();
		List<(string culture, SaveTile start)> placed = [];
		int width = save.Map.tilesWide, height = save.Map.tilesTall;
		int Distance(SaveTile a, SaveTile b) {
			int x = Math.Abs(a.X - b.X), y = Math.Abs(a.Y - b.Y);
			if (save.Map.wrapHorizontally) x = Math.Min(x, width - x);
			if (save.Map.wrapVertically) y = Math.Min(y, height - y);
			return x + y;
		}

		foreach (var culture in playing.Take(free.Count).GroupBy(c => c.cultureGroupKey)) {
			foreach (Civilization civ in culture) {
				var kin = placed.Where(p => p.culture == civ.cultureGroupKey).ToList();
				SaveTile start = placed.Count == 0 ? free[0]
					: kin.Count > 0 ? free.MinBy(t => kin.Min(p => Distance(t, p.start)))
					: free.MaxBy(t => placed.Min(p => Distance(t, p.start)));
				free.Remove(start);
				placed.Add((civ.cultureGroupKey, start));
			}
		}
		// AddPlayer hands the starts out in the order of the players.
		var order = playing.Take(placed.Count).GroupBy(c => c.cultureGroupKey).SelectMany(c => c).ToList();
		save.Map.startingLocations = playing.Take(placed.Count).Select(c => placed[order.IndexOf(c)].start).Concat(free).ToList();
	}

	private void AddPlayer(SaveGame save, Civilization civ, MapGeneratorData generatorData, bool isHuman) {
		SavePlayer player = new() {
			human = isHuman,
			id = ids.CreateID("Player"),
			primaryColorIndex = civ.primaryColorIndex,
			secondaryColorIndex = civ.secondaryColorIndex,
			civilization = civ.name,
			eraCivilopediaName = EraUtils.ANCIENT_TIMES_CVLPD,
			gold = save.Rules.StartingTreasury,
			governmentId = generatorData.defaultGovernment.id,
		};
		save.Players.Add(player);

		if (civ.isBarbarian) {
			player.canBePicked = false;
			return;
		}
		StartingTechs.Give(player, civ.startingTechs, save.Techs, civ.traits.Contains(Civilization.Trait.Scientific));

		SaveTile startingTile = save.Map.startingLocations[save.Players.Count - 2];
		TileLocation startingLocation = new TileLocation(startingTile.X, startingTile.Y);

		// With victory point scoring, each civilization's starting square is
		// a victory location (manual p. 177).
		if (save.VictoryConditions?.VictoryLocations == true
			&& save.Map.tiles.Find(t => t.X == startingTile.X && t.Y == startingTile.Y) is SaveTile startTile
			&& !startTile.overlays.Contains(Tile.TileOverlays.VICTORY_LOCATION)) {
			startTile.overlays.Add(Tile.TileOverlays.VICTORY_LOCATION);
		}

		AddUnit(save, player, save.Rules.StartUnitType1, startingLocation);
		AddUnit(save, player, save.Rules.StartUnitType2, startingLocation);
		if (civ.traits.Contains(Civilization.Trait.Expansionist)) {
			AddUnit(save, player, save.Rules.ScoutUnitType, startingLocation);
		}

		if (save.VictoryConditions?.CaptureTheFlag == true && save.Rules.FlagUnit is string flag
				&& save.UnitPrototypes.Any(p => p.name == flag))
			AddUnit(save, player, flag, startingLocation);

		// Under regicide every civilization starts with its king, under
		// mass regicide with several (see Regicide).
		if (civ.kingUnit != null && save.UnitPrototypes.Any(p => p.name == civ.kingUnit)) {
			for (int i = 0; i < Regicide.StartingKings(save.VictoryConditions, save.Rules); i++) {
				AddUnit(save, player, civ.kingUnit, startingLocation);
			}
		}
	}

	private void AddUnit(SaveGame save, SavePlayer player, string unitType, TileLocation location) {
		if (string.IsNullOrEmpty(unitType)) return;
		var proto = save.UnitPrototypes.Find(p => p.name == unitType);
		if (proto == null) {
			log.Warning("Starting unit {Unit} missing from scenario", unitType);
			return;
		}
		var level = save.ExperienceLevels.First(e => e.key == save.DefaultExperienceLevel);

		SaveUnit unit = new() {
			id = ids.CreateID(unitType),
			name = unitType,
			nationality = player.civilization,
			prototype = unitType,
			owner = player.id,
			previousLocation = new TileLocation(-1, -1),
			currentLocation = location,

			hitPointsRemaining = level.baseHitPoints + proto.hpBonus,
			movePointsRemaining = proto.movement,
			experience = level.key,

			facingDirection = TileDirection.SOUTHEAST,
		};
		save.Units.Add(unit);
	}
}
