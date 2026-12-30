using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// Conquests 1.22 launch and blast rules. See the compatibility audit for
// the reference build and the order of the random draws.
public static class NuclearStrike {

	public static bool NuclearWeaponsAllowed(GameData gameData) {
		return gameData != null && gameData.cities.Any(c => c.GetBuildings()
			.Any(b => b.building.HasWonderFlag(Save.SaveBuilding.WonderFlag.AllowsNuclearWeapons)));
	}

	// The squares a strike on the target hits.
	public static List<Tile> BlastArea(Tile target) {
		return target.GetTilesWithinTileSquare(1).Where(Tile.IsTileValid).Distinct().ToList();
	}

	// Territory and installations can belong to different players. Include
	// both even on empty squares when checking treaties and AI targets.
	public static IEnumerable<Player> AffectedPlayers(Tile target) {
		foreach (Tile tile in BlastArea(target)) {
			if (tile.OwningPlayer() is Player owner)
				yield return owner;
			if (tile.HoldingsOwner() is ID id && EngineStorage.gameData.GetPlayer(id) is Player builder)
				yield return builder;
			foreach (MapUnit unit in tile.unitsOnTile)
				yield return unit.owner;
		}
	}

	public static List<Player> Victims(Player attacker, Tile target) =>
		AffectedPlayers(target).Where(p => p != null && p != attacker).Distinct().ToList();

	// One defense check covers the whole area. The first affected power
	// with active missile defense gets credit for the interception.
	private static Player Defender(GameData gameData, List<Player> victims) =>
		gameData.players.FirstOrDefault(p => victims.Contains(p) && !p.isBarbarians
			&& p.OwnsBuilding(b => b.HasWonderFlag(Save.SaveBuilding.WonderFlag.DecreasesMissileSuccess)));

	public static bool IsDefended(Player attacker, Tile target) =>
		Defender(EngineStorage.gameData, Victims(attacker, target)) != null;

	public static async Task Launch(GameData gameData, MapUnit missile, Tile target, Random random) {
		if (!missile.CanNukeTile(target) || !gameData.mapUnits.Contains(missile))
			return;

		Player attacker = missile.owner;
		List<Player> victims = Victims(attacker, target);
		Player defender = Defender(gameData, victims);
		// Conquests draws even without a defense. Preserve the percentage
		// override for custom OpenCiv3 rules.
		int chance = gameData.rules.MissileInterceptChance;
		bool stopped = chance == 75 ? random.Next(4) != 0 : random.Next(100) < chance;

		// The launch is an act of war on everyone it would hit.
		foreach (Player victim in victims.Where(v => attacker.IsAtPeaceWith(v))) {
			attacker.DeclareWarOn(victim, gameData.turn);
		}

		Treaties.OnAttack(attacker, target.OwningPlayer(), target, gameData);

		// Diplomatic consequences precede the interception branch.
		RecordUse(attacker, victims);
		foreach (Player victim in victims) {
			if (PlayerRelationship.TryGetRelationship(attacker, victim, out var war) && war.AtWar())
				war.launchedNukeThisWar = true;
		}
		missile.hasAttackedThisTurn = true;
		gameData.RemoveUnit(missile);

		if (defender != null && stopped) {
			await target.AnimateAsync(AnimatedEffect.MissileDefense);
			Tell(attacker, TrFormat("The {0} intercepted our {1}.", Tr(defender.civilization.noun, NounContext), missile.GetDisplayName()), target);
			Tell(defender, TrFormat("Our missile defense intercepted an enemy {0}.", missile.GetDisplayName()), target);
			foreach (Player victim in victims.Where(p => p != defender))
				Tell(victim, TrFormat("The {0} intercepted a nuclear missile headed our way.", Tr(defender.civilization.noun, NounContext)), target);
			return;
		}

		await target.AnimateAsync(AnimatedEffect.Nuclear);
		ApplyBlast(gameData, attacker, target, random, victims);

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

	// Direct resolution for a strike known to have got through.
	public static void Detonate(GameData gameData, Player attacker, Tile target, Random random) {
		List<Player> victims = Victims(attacker, target);
		RecordUse(attacker, victims);
		ApplyBlast(gameData, attacker, target, random, victims);
	}

	private static void ApplyBlast(GameData gameData, Player attacker, Tile target, Random random, List<Player> victims) {
		gameData.nuclearFallout++;
		List<Tile> area = BlastArea(target);

		// Only buildings at ground zero are tested, in ruleset order.
		if (target.cityAtTile is City center) {
			foreach (CityBuilding building in center.BombardableBuildings()
				.Where(b => !b.building.allowsCitySize2 && !b.building.allowsCitySize3)
				.OrderBy(b => gameData.Buildings.IndexOf(b.building)).ToList()) {
				if (random.Next(2) == 0)
					center.RemoveBuilding(building);
			}
		}

		foreach (Tile tile in area) {
			if (tile.cityAtTile is City city) {
				int losses = tile == target ? city.residents.Count / 2 : Math.Min(1, city.residents.Count - 1);
				for (int i = 0; i < losses; i++)
					city.RemoveRandomCitizen(random);
			}

			bool airfield = tile.HasAirfield;
			if (!tile.HasCity())
				tile.DestroyAllImprovements();
			if (tile.CanReceivePollution())
				tile.Pollute();

			foreach (MapUnit unit in tile.unitsOnTile.OrderBy(u => u.id.GetN).ToList()) {
				// A lost transport takes its cargo with it. Army members
				// contribute to the formation's HP and never roll separately.
				if (!gameData.mapUnits.Contains(unit) || unit.IsInArmy())
					continue;
				if (!(airfield && unit.IsAirUnit()) && Survives(unit, random))
					continue;
				if (unit.owner != attacker)
					Attitude.OnUnitKilled(unit.owner, attacker, nuclear: true);
				gameData.RemoveUnit(unit);
			}
		}

		foreach (Player victim in victims)
			Attitude.RecordWarDamage(victim, attacker, 8);

		// The civs involved see what is left of the squares they know.
		foreach (Player witness in victims.Append(attacker)) {
			foreach (Tile tile in area.Where(witness.tileKnowledge.isTileKnown)) {
				witness.tileKnowledge.TileSeen(tile);
			}
		}
	}

	private static bool Survives(MapUnit unit, Random random) {
		if (unit.unitType.nuclearWeapon)
			return true;

		int defense = unit.unitType.defense;
		if (unit.IsArmy()) {
			List<MapUnit> members = unit.ArmyMembers();
			if (members.Count == 0)
				return false;
			if (members.All(m => m.unitType == members[0].unitType) && members[0].unitType.nuclearWeapon)
				return true;
			defense = (members.Sum(m => m.unitType.defense) + members.Count / 2) / members.Count;
		}

		int hp = unit.CombatHitPoints();
		if (defense <= 0 || (!unit.IsAirUnit() && hp <= 1) || random.Next(3) != 0)
			return false;

		if (!unit.isFortified && !unit.onAirSuperiority)
			unit.CancelStandingOrders();
		int remaining = Math.Max(1, hp / 2);
		if (unit.IsArmy()) {
			for (int i = hp; i > remaining; i--)
				unit.TakeHit(null, CombatRole.Defense);
		} else {
			unit.hitPointsRemaining = remaining;
		}
		return true;
	}

	private static void RecordUse(Player attacker, List<Player> victims) {
		attacker.usedNuclearWeapons = true;
		foreach (Player victim in victims) {
			victim.EnsureRelationshipExists(attacker);
			victim.playerRelationships[attacker.id].nukedUs = true;
		}
	}

	private static void Tell(Player player, string message, Tile tile) {
		if (player.isHuman) {
			new MsgShowTemporaryPopup(player.id, message, tile).send();
		}
	}
}
