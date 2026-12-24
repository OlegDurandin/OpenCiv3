using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// A Tactical Nuke or an ICBM going off. What it does, after Civ3:
//
// - Nobody builds nuclear weapons until someone completes the Manhattan
//   Project (Civilopedia).
// - A civ with Strategic Missile Defense shoots down a nuclear missile aimed
//   at one of its cities 75% of the time (Civilopedia). Players found it
//   stops tactical nukes as well as ICBMs (MattPilot, Apolyton 2004) and only
//   guards the cities themselves, so a strike next to a city gets through.
// - Every unit on the target square and the eight around it, whoever owns
//   it, survives a military unit 50% of the time; others are destroyed
//   (manual pp.104 and 110).
// - The city struck loses half its people (manual) and half its buildings
//   (players on CivFanatics, 2004), but never a wonder; we spare the palace
//   too, as bombardment does.
// - The land squares around the impact square become polluted (manual p.104).
// - Roads and other improvements on the squares hit are blown away
//   (planetfall and tjs282, CivFanatics); a city's square keeps its own.
// - Its fallout warms the world (Civilopedia), see GlobalWarming.
// - The civs hit hold it against the attacker with 32 points, all others
//   with 16, for good (Bamspeedy, PTW 1.01 debug mode).
//
// Ours: cities next to the impact square lose no one, a strike on a civ we
// are at peace with declares war on it, and a missile shot down costs no
// goodwill.
public static class NuclearStrike {
	public const int UnitSurvivalPercent = 50;
	public const int BuildingSurvivalPercent = 50;

	public static bool NuclearWeaponsAllowed(GameData gameData) {
		return gameData != null && gameData.cities.Any(c => c.GetBuildings()
			.Any(b => b.building.HasWonderFlag(Save.SaveBuilding.WonderFlag.AllowsNuclearWeapons)));
	}

	// The squares a strike on the target hits.
	public static List<Tile> BlastArea(Tile target) {
		return target.GetTilesWithinRankDistance(1);
	}

	// The civs, other than the attacker, whose cities, units or land a strike
	// on the target would hit.
	public static List<Player> Victims(Player attacker, Tile target) {
		List<Tile> area = BlastArea(target);
		IEnumerable<Player> unitOwners = area.SelectMany(t => t.unitsOnTile).Select(u => u.owner);
		IEnumerable<Player> landOwners = new[] { target.cityAtTile?.owner, target.OwningPlayer() };
		return unitOwners.Concat(landOwners)
			.Where(p => p != null && p != attacker)
			.Distinct()
			.ToList();
	}

	// Whether the target city's owner has Strategic Missile Defense.
	public static bool IsDefended(Player attacker, Tile target) {
		City city = target.cityAtTile;
		return city != null && city.owner != attacker && city.owner.cities.Any(c => c.GetBuildings()
			.Any(b => b.building.HasWonderFlag(Save.SaveBuilding.WonderFlag.DecreasesMissileSuccess)));
	}

	public static async Task Launch(GameData gameData, MapUnit missile, Tile target, Random random) {
		Player attacker = missile.owner;
		List<Player> victims = Victims(attacker, target);

		// The launch is an act of war on everyone it would hit.
		foreach (Player victim in victims.Where(v => attacker.IsAtPeaceWith(v))) {
			attacker.DeclareWarOn(victim, gameData.turn);
		}

		// Record the launch before interception. The permanent diplomatic
		// penalty still applies only if the warhead actually detonates.
		foreach (Player victim in victims) {
			if (PlayerRelationship.TryGetRelationship(attacker, victim, out var war) && war.AtWar())
				war.launchedNukeThisWar = true;
		}
		missile.hasAttackedThisTurn = true;
		gameData.RemoveUnit(missile);

		if (IsDefended(attacker, target) && random.Next(100) < gameData.rules.MissileInterceptChance) {
			await target.AnimateAsync(AnimatedEffect.MissileDefense);
			City city = target.cityAtTile;
			Tell(attacker, TrFormat("Our {0} was shot down by the missile defense of {1}.", missile.GetDisplayName(), city.name), target);
			Tell(city.owner, TrFormat("Our missile defense shot down an enemy {0} over {1}.", missile.GetDisplayName(), city.name), target);
			return;
		}

		await target.AnimateAsync(AnimatedEffect.Nuclear);
		Detonate(gameData, attacker, target, random);

		foreach (Player p in gameData.players.Where(p => p.isHuman)) {
			if (p == attacker) {
				Tell(p, Tr("Our nuclear strike has hit its target."), target);
			} else if (victims.Contains(p)) {
				Tell(p, TrFormat("The {0} have struck us with nuclear weapons!", Tr(attacker.civilization.noun, NounContext)), target);
			} else {
				Tell(p, TrFormat("The {0} have used nuclear weapons!", Tr(attacker.civilization.noun, NounContext)), target);
			}
		}
	}

	// The blast itself, once the missile gets through.
	public static void Detonate(GameData gameData, Player attacker, Tile target, Random random) {
		List<Player> victims = Victims(attacker, target);
		List<Tile> area = BlastArea(target);

		foreach (MapUnit unit in area.SelectMany(t => t.unitsOnTile).ToList()) {
			// A transport's cargo goes down with it.
			if (!gameData.mapUnits.Contains(unit)) {
				continue;
			}
			if (unit.IsCombatUnit() && random.Next(100) < UnitSurvivalPercent) {
				continue;
			}
			if (unit.owner != attacker) {
				Attitude.OnUnitKilled(unit.owner, attacker);
			}
			gameData.RemoveUnit(unit);
		}

		if (target.cityAtTile is City city) {
			int dead = city.residents.Count / 2;
			for (int i = 0; i < dead; i++) {
				city.RemoveRandomCitizen();
			}
			foreach (CityBuilding building in city.GetBuildings().Where(b => !IsSpared(b.building)).ToList()) {
				if (random.Next(100) >= BuildingSurvivalPercent) {
					city.RemoveBuilding(building);
				}
			}
		}

		// The blast sweeps away roads, irrigation, mines and the like, but a
		// city's own square keeps its streets.
		foreach (Tile tile in area.Where(t => !t.HasCity())) {
			foreach (TerrainImprovement improvement in tile.overlays.GetManMadeImprovements().ToList()) {
				tile.overlays.Remove(improvement);
			}
		}

		TerrainImprovement pollution = gameData.terrainImprovements.Find(t => t.key == Tile.TileOverlays.POLLUTION);
		foreach (Tile tile in area.Where(t => t != target && t.IsLand() && !t.HasPollution())) {
			tile.overlays.Add(pollution);
		}

		// The civs involved see what is left of the squares they know.
		foreach (Player witness in victims.Append(attacker)) {
			foreach (Tile tile in area.Where(witness.tileKnowledge.isTileKnown)) {
				witness.tileKnowledge.TileSeen(tile);
			}
		}

		attacker.usedNuclearWeapons = true;
		gameData.nuclearFallout += 1;
		foreach (Player victim in victims) {
			victim.EnsureRelationshipExists(attacker);
			victim.playerRelationships[attacker.id].nukedUs = true;
		}
	}

	private static bool IsSpared(Building building) {
		return building.greatWonderProperties != null || building.isSmallWonder || building.isCenterOfEmpire;
	}

	private static void Tell(Player player, string message, Tile tile) {
		if (player.isHuman) {
			new MsgShowTemporaryPopup(player.id, message, tile).send();
		}
	}
}
