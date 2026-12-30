using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Serilog;
using C7Engine.Lua;
using C7Engine.Pathing;
using System.Threading.Tasks;
using C7Engine;

[assembly: InternalsVisibleTo("EngineTests")]
namespace C7GameData {
	public class GameData {
		private static ILogger log = Log.ForContext<GameData>();

		public int seed = -1;   //change here to set a hard-coded seed
		public WorldCharacteristics worldCharacteristics;
		public int turn { get; set; }
		public static Random rng; // TODO: Is GameData really the place for this?
		private readonly GameRandom gameRandom;
		internal bool UseCiv3Random => gameRandom.IsConquests;
		internal ulong? RandomState => !UseCiv3Random && gameRandom.State == unchecked((ulong)seed) ? null : gameRandom.State;
		public ID.Factory ids = new();
		public GameMap map { get; set; }
		public List<Player> players = new List<Player>();
		public List<TerrainType> terrainTypes = new List<TerrainType>();
		public List<TerrainImprovement> terrainImprovements = [];
		public List<Resource> Resources = new List<Resource>();
		public List<MapUnit> mapUnits { get; set; } = new List<MapUnit>();
		public List<UnitPrototype> unitPrototypes = new();
		public List<Building> Buildings = new();
		public List<Inflow> Inflows = new();

		// The names of all great wonders that have been built.
		public HashSet<string> GreatWondersBuilt = new();
		public UnitedNations.State unitedNations = new();

		// The fallout of the nuclear blasts so far, which warms the world;
		// see GlobalWarming.
		public int nuclearFallout = 0;

		// The era of the last barbarian uprising, or null in a game that has
		// not looked yet; see BarbarianInteractions.
		public int? uprisingEra;
		public List<Volcanoes.ActiveVolcano> activeVolcanoes = new();

		public List<City> cities = new List<City>();

		internal List<Civilization> civilizations = new List<Civilization>();
		internal HashSet<CultureGroup> cultureGroups = new HashSet<CultureGroup>();
		internal HashSet<Alliance> alliances;
		internal Dictionary<Alliance, Alliance> allianceWars = new Dictionary<Alliance, Alliance>();

		public List<ExperienceLevel> experienceLevels = new List<ExperienceLevel>();
		public List<Tech> techs = new();
		public List<CitizenType> citizenTypes = new();
		public List<Terraform> Terraforms = new();
		public List<Government> governments = new();
		public List<WorldSize> worldSizes = new();
		public List<Difficulty> difficulties = new();
		public Difficulty gameDifficulty = new();
		// Offset of the five-position aggression setting from Normal.
		public int aggressionOffset;

		// JSON restores the selected difficulty separately from the list.
		public int DifficultyIndex => difficulties.FindIndex(d => d == gameDifficulty
			|| (d.id != null && d.id == gameDifficulty?.id));
		public string defaultExperienceLevelKey;
		public ExperienceLevel defaultExperienceLevel;
		public Rules rules;
		public TimeOptions timeOptions;
		public ScenarioPlague plague;
		public Dictionary<string, List<HistTurnRecord>> history;
		public List<ReplayEvent> replay = new();
		// Optional per-game observer for scenario runs. Never stored in saves.
		internal Action<Player, string> scenarioTrace;
		internal enum CityEvent { OwnerChanged, Quelled, Starvation, Stockpile }
		internal Action<City, CityEvent> cityEconomyTrace;
		// The borders as last recorded in the replay. Read from it when needed.
		internal Dictionary<(int X, int Y), ID> replayBorders;
		public Codex Codex;
		public PediaIcons pediaIcons;

		public VictoryConditions victoryConditions;
		public List<IVictory> victories = new();
		public bool gameOver;
		public int? civ3VictoryType;
		public Player winner;

		// GAME.VictoryType values are not indexes into the enabled victories.
		// Keep the numeric code, including unknown values, in the save.
		public string Civ3ResultTitle => civ3VictoryType switch {
			0 => "Domination",
			1 => "Conquest",
			2 => "Cultural",
			3 => "Diplomatic",
			4 => "Space Race",
			5 => "Time Limits",
			6 => "Retirement",
			7 => "Wonder",
			8 => "Victory Points",
			_ => null
		};

		// Everyone who won: the winner and, in a coalition game, its locked
		// alliance.
		public List<Player> Winners() {
			// Retirement records the score leader, without awarding a victory.
			return winner == null || civ3VictoryType == 6 ? [] : Coalition.Members(this, winner);
		}

		// Read-only access to the civilizations in the ruleset, for UI that
		// needs to browse all of them (e.g. the Codex).
		public IReadOnlyList<Civilization> Civilizations => civilizations;

		public BarbarianInfo barbarianInfo = new BarbarianInfo();

		public StrengthBonus fortificationBonus;
		public StrengthBonus riverCrossingBonus;
		public StrengthBonus cityLevel1DefenseBonus;
		public StrengthBonus cityLevel2DefenseBonus;
		public StrengthBonus cityLevel3DefenseBonus;

		public int healRateInFriendlyField;
		public int healRateInNeutralField;
		public int healRateInHostileField;
		public int healRateInCity;

		public bool observerMode = false;
		public bool showGridCoordinates = false;
		public bool revealMap = false;

		public string scenarioSearchPath;   //legacy from Civ3, we'll probably have a more modern format someday but this keeps legacy compatibility

		internal BehaviorEngine luaBehaviorEngine;
		internal GameMode.Config gameModeConfig;

		// The cached trade network for all players. This is invalidated whenever
		// a road is built or a city is created/destroyed.
		private TradeNetwork tradeNetwork;
		internal int TradeNetworkRevision { get; private set; }

		// An action called after initialization of EngineStorage
		internal Action onGameCreation;

		public GameData(int customSeed = -1, ulong? randomState = null, bool useCiv3Random = false) {
			map = new GameMap();
			seed = customSeed == -1 && !useCiv3Random ? Random.Shared.Next() : customSeed;
			gameRandom = new GameRandom(randomState ?? unchecked((ulong)seed), useCiv3Random);
			rng = gameRandom;
			log.Information($"Seed is {seed}");
		}

		// Returns the first human player in the set of players, or the first
		// non-barbarian player if we're in observer mode (where the human player
		// is no longer marked as human).
		public Player GetFirstHumanPlayer() {
			foreach (Player p in players) {
				if (p.isHuman) {
					return p;
				}
			}

			if (observerMode) {
				foreach (Player p in players) {
					if (!p.isBarbarians) {
						return p;
					}
				}
			}

			return null;
		}

		public List<Player> GetRivals(Player player) {
			return players.Where(p => !p.isBarbarians && p != player && !p.defeated).ToList();
		}

		public List<Player> GetKnownRivals(Player player) {
			var rivals = GetRivals(player);
			return rivals.Where(x => player.playerRelationships.ContainsKey(x.id)).ToList();
		}

		public MapUnit GetUnit(ID id) {
			return mapUnits.Find(u => u.id == id);
		}

		public Player GetPlayer(ID id) {
			return players.Find(p => p.id == id);
		}

		public Tech GetTech(ID id) {
			return id is not null && id == Rules.FutureTechId ? rules?.FutureTech : techs.Find(p => p.id == id);
		}

		public ExperienceLevel GetExperienceLevelAfter(ExperienceLevel experienceLevel) {
			int n = experienceLevels.IndexOf(experienceLevel);
			if (n >= 0 && n + 1 < experienceLevels.Count)
				return experienceLevels[n + 1];
			return null;
		}
		public ExperienceLevel GetExperienceLevelBefore(ExperienceLevel experienceLevel) {
			int n = experienceLevels.IndexOf(experienceLevel);
			if (n - 1 >= 0)
				return experienceLevels[n - 1];
			return null;
		}

		// Players are in an active locked war (can't make peace)
		private bool AreAlliancesInLockedWar(Alliance one, Alliance other) {
			if (one == null || other == null) return false;
			if (one.additionalEnemies?.Contains(other.index) == true || other.additionalEnemies?.Contains(one.index) == true) return true;
			return allianceWars.Any(
				kvp => ((kvp.Key.name == one.name && kvp.Value.name == other.name)
					|| (kvp.Key.name == other.name && kvp.Value.name == one.name)));
		}
		public bool AreInLockedWar(Player one, Player other) {
			return AreAlliancesInLockedWar(one.alliance, other.alliance) && one != other;
		}

		// Both players are part of the same alliance (can't declare war)
		// We exclude ourselves from this.
		private bool AreInSameAlliance(Alliance one, Alliance other) {
			return one != null && other != null && one == other;
		}
		public bool AreInLockedPeace(Player one, Player other) {
			return AreInSameAlliance(one.alliance, other.alliance) && one != other;
		}

		// popGoodyHuts: whether huts now inside a civ's borders are consumed,
		// which shouldn't happen when merely loading a game.
		public void UpdateTileOwners(bool popGoodyHuts = true) {
			// A border sweep changes claims, but not terrain or units. Remember
			// discoveries separately for each side of a disputed border.
			Dictionary<Player, HashSet<Tile>> observed = new();
			foreach (City city in cities) {
				if (city.residents.Count == 0) {
					continue; // skip destroyed cities
				}

				city.location.owningCity = city;

				foreach (Tile t in city.GetTilesWithinBorders()) {
					// If another city has claim to this tile, we need to resolve
					// that conflict.
					if (t.owningCity != null && ResolveTileOwnershipConflict(t.owningCity, city, t, out City winnerCity)) {
						t.owningCity = winnerCity;
					} else {
						t.owningCity = city;
					}

					var owner = t.owningCity.owner;
					if (!observed.TryGetValue(owner, out var seen))
						observed.Add(owner, seen = new());
					owner.tileKnowledge.ObserveBorder(t, seen);
				}
			}

			foreach (Player player in players) {
				player.tileKnowledge.RecomputeActiveTiles();
				player.UpdateResourcesInBorders(map.tiles.Where(t => t.owningCity?.owner == player));

				foreach (Tile t in player.tileKnowledge.knownTiles.Where(t => t.owningCity == null &&
					HasOwnedEdge(t)).ToList()) {
					// Law VII
					TryResolveOpposingNeighbors(t, TileDirection.NORTHWEST, TileDirection.SOUTHEAST);
					if (t.owningCity != null) continue;
					// Law VIII
					TryResolveOpposingNeighbors(t, TileDirection.NORTHEAST, TileDirection.SOUTHWEST);
				}
			}

			if (popGoodyHuts) {
				PopGoodyHutsInsideBorders();
			}
		}

		// Expanding borders may inspect the entire known world for every
		// player. Only the result of the edge test is needed, not an array.
		internal static bool HasOwnedEdge(Tile tile) {
			bool Owned(TileDirection direction) =>
				tile.neighbors.TryGetValue(direction, out var neighbor) && neighbor.owningCity != null;
			return Owned(TileDirection.NORTHEAST) || Owned(TileDirection.NORTHWEST)
				|| Owned(TileDirection.SOUTHEAST) || Owned(TileDirection.SOUTHWEST);
		}

		// A hut inside a civ's borders is consumed by that civ, as if one of
		// its units had entered it.
		private void PopGoodyHutsInsideBorders() {
			List<Tile> huts = map.tiles.Where(t => t.HasGoodyHut() && t.owningCity != null).ToList();
			foreach (Tile hut in huts) {
				// A hut outcome can found a city and re-run this, popping
				// other huts in the meantime.
				if (!hut.HasGoodyHut() || hut.owningCity == null || hut.owningCity.owner.isBarbarians) {
					continue;
				}
				GoodyHutInteractions.PopHut(this, hut.owningCity.owner, hut);
			}
		}

		private void TryResolveOpposingNeighbors(Tile t, TileDirection dirA, TileDirection dirB) {
			if (!t.neighbors.TryGetValue(dirA, out Tile a) || !t.neighbors.TryGetValue(dirB, out Tile b)) return;
			if (a.owningCity == null || b.owningCity == null) return;
			if (a.owningCity.owner != b.owningCity.owner) return;
			if (!ResolveTileOwnershipConflict(a.owningCity, b.owningCity, t, out City winnerCity)) return;

			// Law II
			if (t.baseTerrainType.Key == "ocean" && t.RankDistanceTo(winnerCity.location) > 2) {
				t.owningCity = null;
				return;
			}
			t.owningCity = winnerCity;
			winnerCity.owner.tileKnowledge.AddTileToKnown(t, recomputeActiveTiles: true);
		}

		public void UpdateTileOwnersOnCityDestruction(City city, List<Tile> previousBorders = null) {
			city.location.owningCity = null;

			// A transfer can shrink the cultural radius by several rings.
			var borderTiles = previousBorders ?? city.GetTilesWithinBorders();
			var borderTileIds = borderTiles.Select(x => x.Id).ToHashSet();

			foreach (Tile tile in borderTiles) {
				tile.owningCity = null;

				// Aggressively remove ownership from edge neighbors around the city outside the natural border.
				// This clears out tile ownership due to Law VII or Law VIII.
				// Regular tile ownership update will re-assign ownership where needed.
				foreach (var fringeTile in tile.GetEdgeNeighbors().Where(x => !borderTileIds.Contains(x.Id))) {
					if (fringeTile.HasCity()) // skip encountered cities, just in case
						continue;

					fringeTile.owningCity = null;
				}
			}

			UpdateTileOwners();
		}

		// `where` is where the civilization lost its last city or settler: a
		// computer player may be reborn near it (see Respawn).
		public void CheckForCivDestructionAndNotifyUi(Player player, Tile where = null) {
			if (this.CheckForCivDestruction(player) && !Respawn.TryRespawn(this, player, where)) {
				DestroyCivilization(player);
			}
		}

		// Takes a civilization out of the game: its units are removed and
		// everyone is told.
		public void DestroyCivilization(Player player) {
			if (player.defeated) {
				return;
			}
			this.CivDestructionCallback(player);
			Colonies.RemoveAllOf(this, player);
			Installations.RemoveAllOf(this, player);

			// Let the UI know about the civ destruction.
			if (player.id == EngineStorage.uiControllerID) {
				new MsgPlayerDefeated(EngineStorage.uiControllerID).send();
			} else {
				new MsgCivilizationDestroyed(EngineStorage.uiControllerID, player.civilization).send();
			}

			// "If at any time you are the only civilization left standing,
			// you're proclaimed ruler of the world" (manual p. 175): no need
			// to wait for the end of the turn.
			if (victories.Any(v => v is ConquestVictory)) {
				TurnHandling.CheckVictory(this);
			}
		}

		private bool CheckForCivDestruction(Player player) {
			// TODO: Implement the full set of conditions for destroying a civ;
			// handling cases like 1 city elimination, regicide, settlers that
			// are still alive, etc.
			if (player.isBarbarians) {
				return false;
			}
			if (player.RemainingCities() > 0) {
				return false;
			}
			if (player.units.Any(u => u.unitType.isSettler)) {
				return false;
			}

			return true;
		}

		private void CivDestructionCallback(Player player) {
			if (!player.isBarbarians) {
				foreach (var rival in players.Where(p => p.mobilized && PlayerRelationship.AtWar(p, player)))
					rival.mobilized = false;
			}
			player.mobilized = false;
			// Mark player as defeated, so when we start removing units,
			// we don't have to check each time if the civ is destroyed
			player.defeated = true;
			if (!player.isBarbarians) {
				Treaties.OnElimination(this, player);
				Replay.Record(this, ReplayKind.CivilizationDestroyed, player, null, null);
			}

			// Removing a transport also removes its passengers, which can
			// precede the ship in this list. Read the new tail after each removal.
			while (player.units.Count > 0) {
				RemoveUnit(player.units[^1]);
			}

			// Remove this civ from all other player's relationships.
			foreach (Player p in players) {
				p.playerRelationships.Remove(player.id);
			}
		}

		// Translates text that a Lua script shows to players, such as a
		// string.format pattern.
		[LuaMethod]
		public string Tr(string message) {
			return Translation.Tr(message);
		}

		[LuaMethod]
		public void SendMessageToUiFromLua(ID receiver, string message, Tile location) {
			log.Information($"[LUA API] - {message}");
			new MsgShowTemporaryPopup(receiver, message, location).send();

		}

		public async Task DisbandUnit(MapUnit unit) {
			log.Information($"Player {unit.owner} disbands unit: {unit}");

			var disbandFunction = this.luaBehaviorEngine.ImportFunc<Action<MapUnit>>("gameplay.units.disband");
			disbandFunction.Invoke(unit);

			await unit.animateAsync(MapUnit.AnimatedAction.DEATH, AnimationEnding.Pause);

			// A disbanded army, or a transport disbanded on land, lets its units go
			// rather than taking them with it.
			if (unit.location.IsLand()) {
				foreach (MapUnit cargo in unit.location.unitsOnTile.Where(u => u.IsLoadedIn(unit)).ToList()) {
					cargo.loadedOnUnitId = null;
					cargo.Wake();
				}
			}

			RemoveUnit(unit);
		}

		internal void RemoveUnit(MapUnit unit) => RemoveUnit(unit, pickedUp: false);

		internal void RemoveUnit(MapUnit unit, bool pickedUp) {
			// A king aboard a sinking ship can eliminate its entire owner.
			// Finish removing the ship and all its passengers first, or the
			// elimination sweep will remove that same transport a second time.
			bool kingLost = RemoveUnitAndCargo(unit, pickedUp);
			var owner = unit.owner;
			if (owner.defeated) return;
			if (kingLost && Regicide.LostLastKing(this, owner))
				Regicide.Eliminate(this, owner);
			else
				CheckForCivDestructionAndNotifyUi(owner, unit.location);
		}

		private bool RemoveUnitAndCargo(MapUnit unit, bool pickedUp) {
			bool kingLost = unit.unitType.isKing;
			if (!pickedUp && unit.unitType.isFlag && ScenarioFlags.Enabled(this))
				scenarioTrace?.Invoke(unit.owner, $"lost/{unit.unitType.name}/{(unit.owner.defeated ? "elimination" : "unescorted")}");
			ScenarioFlags.Drop(this, unit);
			if (scenarioTrace != null && Tile.IsTileValid(unit.location) && unit.IsWaterUnit() && unit.unitType.capacity > 0 && !unit.IsEmpty())
				scenarioTrace(unit.owner, $"transport-lost/{unit.id}/{unit.location.XCoordinate},{unit.location.YCoordinate}");
			// The units it carries go down with it.
			if (Tile.IsTileValid(unit.location) && unit.unitType.capacity > 0) {
				foreach (MapUnit cargo in unit.location.unitsOnTile.Where(u => u.IsLoadedIn(unit)).ToList()) {
					kingLost |= RemoveUnitAndCargo(cargo, pickedUp: false);
				}
			}

			// Set unit's hit points to zero to indicate that it's no longer alive. Ultimately we may not want to do this. I'm only doing it right
			// now since this way all the UI needs to do to check if the selected unit has been destroyed is to check its hit points.
			unit.hitPointsRemaining = 0;
			unit.movementPoints.onConsumeAll();

			if (unit.currentAI != null) {
				unit.currentAI.UpdateOnDeath();
				unit.currentAI = null;
			}

			// EngineStorage.animTracker.endAnimation(unit, false);   TODO: Must send message instead of call directly
			unit.location.unitsOnTile.Remove(unit);
			CheckBlockadeChange(unit, unit.location, null);
			mapUnits.Remove(unit);

			Player owner = unit.owner;
			owner.units.Remove(unit);

			log.Information($"Player {owner} removed unit: {unit}");

			// Probably could be optimized, by checking if this unit had radar,
			// or if there are other units on the tile,
			// but I don't want to this prematurely here,
			// since there might be things I am taking into account,
			// and end up introducing a bunch of bugs.
			// If it ends up being a problem, we could certainly look into this more.
			owner.tileKnowledge.RecomputeActiveTiles();

			return kingLost;
		}

		internal MapUnit SpawnUnit(Player player, UnitPrototype proto, Tile tile) {
			// TODO: consolidate unit spawning routines (here)

			var defaultExpLevel = this.defaultExperienceLevel;
			var barbExpLevel = this.experienceLevels.First(e => e.baseHitPoints == this.barbarianInfo.maxHitpoints);

			MapUnit newUnit = proto.GetInstance(this.GenerateID(proto.name), proto, player, location: tile);

			newUnit.experienceLevel = player.isBarbarians ? barbExpLevel : defaultExpLevel;
			newUnit.experienceLevelKey = player.isBarbarians ? barbExpLevel.key : defaultExpLevel.key;
			newUnit.hitPointsRemaining = newUnit.maxHitPoints;

			tile.unitsOnTile.Add(newUnit);
			CheckBlockadeChange(newUnit, null, tile);
			this.mapUnits.Add(newUnit);
			player.units.Add(newUnit);

			log.Debug("New unit of type {type} added at {tile} for player {player}",
				proto.name, tile, player);

			return newUnit;
		}

		public int TechCostFor(Tech tech, Player player) {
			int progress = player.currentlyResearchedTech == tech.id ? player.beakers : 0;
			return Math.Max(0, FullTechCostFor(tech, player) - progress);
		}

		internal int FullTechCostFor(Tech tech, Player player) {
			// Conquests scales the base cost before the contact discount. Both
			// the difficulty cap and accelerated production apply at this step.
			int normal = gameDifficulty.HumanCostFactor > 0 ? gameDifficulty.HumanCostFactor : 10;
			int ai = gameDifficulty.AiCostFactor > 0 ? gameDifficulty.AiCostFactor : normal;
			int scale = player.isHuman ? normal : ai;
			if (rules?.FastProduction == true) scale /= 2;
			scale = Math.Clamp(scale, 1, normal);
			long adjusted = (long)tech.Cost * scale;

			// Future technologies have a fixed base cost even if other leaders
			// have already completed more iterations.
			if (!tech.IsFutureTech) {
				int known = 0, living = 0;
				foreach (Player other in players) {
					if (other.isBarbarians || other.defeated || !other.isIncludedInGame) continue;
					++living;
					if (other != player && player.playerRelationships.ContainsKey(other.id) && other.HasTech(tech.id))
						++known;
				}
				int divisor = Math.Max(1, living * 7 / 4);
				adjusted = adjusted * (divisor - known) / divisor;
			}

			long cost = Math.Max(1, map.techRate * adjusted / (10L * Math.Min(ai, normal)));
			return (int)Math.Min(cost, int.MaxValue);
		}

		public TradeNetwork GetTradeNetwork() {
			if (tradeNetwork == null) {
				tradeNetwork = new(this);
			}
			return tradeNetwork;
		}

		internal void CheckBlockadeChange(MapUnit unit, Tile from, Tile to) {
			if (tradeNetwork != null && (tradeNetwork.BlockadeChanged(unit, from) || tradeNetwork.BlockadeChanged(unit, to)))
				InvalidateCachedTradeNetwork();
		}

		public void InvalidateCachedTradeNetwork() {
			if (tradeNetwork != null) {
				TradeNetworkRevision++;
				if (tradeNetwork.UsesOpeningWaters)
					foreach (var player in players) player.openingTradeWaters = null;
			}
			tradeNetwork = null;
		}

		// Rules taken from https://forums.civfanatics.com/threads/the-eight-laws-of-border-dynamics.106882/
		private bool ResolveTileOwnershipConflict(City a, City b, Tile t, out City owner) {
			owner = null;
			if (a.Equals(b)) { owner = a; return true; }

			int aRank = a.location.RankDistanceTo(t);
			int bRank = b.location.RankDistanceTo(t);

			// Law I
			// Cities can claim tiles of rank n+1, where n is the city's expansion level
			if (a.GetBorderExpansionLevel() + 1 < aRank && b.GetBorderExpansionLevel() + 1 >= bRank) { owner = b; return true; }
			if (b.GetBorderExpansionLevel() + 1 < bRank && a.GetBorderExpansionLevel() + 1 >= aRank) { owner = a; return true; }

			// Law III
			// The city with the lowest rank claim gets the tile.
			if (aRank > bRank) { owner = b; return true; }
			if (aRank < bRank) { owner = a; return true; }

			// Law IV
			// If the ranks are equal, the city with more culture gets the tile.
			if (a.GetCulture() + a.GetCulturePerTurn() < b.GetCulture() + b.GetCulturePerTurn()) { owner = b; return true; }
			if (a.GetCulture() + a.GetCulturePerTurn() > b.GetCulture() + b.GetCulturePerTurn()) { owner = a; return true; }

			// Law V
			// If the cultures are equal the oldest city gets the tile.
			// Old saves may lack a founding date. Unknown is not turn zero.
			if (a.foundedTurn is int first && b.foundedTurn is int second && first != second) {
				owner = first < second ? a : b;
				return true;
			}

			// Law VI
			// Starting North of the disputed tile, we go counter-clockwise
			// trying to find the first tile that has one of the competing cities.
			// We start at (rank - 1) because the rank distance does not necessarily reflect the actual "ring"
			// the city tile is in, so a tile at rank 3, could well mean it's in the 2nd ring.
			for (int r = aRank - 1; r <= aRank; r++) {
				if (r <= 0) continue;
				Tile winner = t.FindInRing(r, tile => tile.HasCity() && (tile.cityAtTile == a || tile.cityAtTile == b), false);
				if (winner == null) continue;
				// During a transfer the border sweep may not have restored this city tile yet.
				owner = winner.cityAtTile;
				return true;
			}

			// should never happen, if it does some part of the algorithm has gone wrong
			throw new Exception($"Failed to resolve ownership of {t} between {a.name} and {b.name}, something went wrong");
		}
	}

	public static class GameDataUtils {
		public static ID GenerateID(this GameData gameData, string identifier) {
			return gameData.ids.CreateID(identifier);
		}
	}
}
