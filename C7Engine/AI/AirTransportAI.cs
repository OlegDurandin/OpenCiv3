using System.Collections.Generic;
using System.Linq;
using C7Engine.AI.UnitAI;
using C7GameData;
using Serilog;

namespace C7Engine.AI;

// Troops an AI moves by air, by the rules in MapUnit_AirTransport. Our own
// plan: in a war, or while mustering for one, airports far behind the front
// send their reserves to those near it; paratroopers and helicopters land
// next to an enemy city seen empty, or on an enemy's supply of a strategic
// resource, whose road they then tear up.
internal static class AirTransportAI {
	private static readonly ILogger log = Log.ForContext(typeof(AirTransportAI));

	private const int FrontRange = 6;
	private const int FullGarrison = 5;

	internal static bool Raider(UnitPrototype type) => type.actions.Contains(UnitAction.Airdrop);

	internal static void Execute(Player player, HashSet<MapUnit> assigned, GameData game) {
		if (player.isHuman || player.isBarbarians) return;
		bool war = PlayerRelationship.IsInAnyWar(player, game.players);
		if (!war && player.campaign == null) return;
		Airlift(player, assigned, game);
		if (war) Airdrop(player, assigned, game);
	}

	private static List<MapUnit> Guards(Player player, City city) =>
		city.location.unitsOnTile.Where(u => GarrisonAI.Guard(u, player)).ToList();

	// How badly a town needs more troops: 0 sends them, 1 neither.
	private static int Need(Player player, City city, List<Tile> enemies) =>
		GarrisonAI.AtRisk(city) ? 4
		: player.campaign?.Muster == city.id ? 3
		: enemies.Any(t => t.continent == city.location.continent && t.DistanceTo(city.location) <= FrontRange) ? 2 : 0;

	private static void Airlift(Player player, HashSet<MapUnit> assigned, GameData game) {
		var airports = player.cities.Where(MapUnit.HasAirport).ToList();
		if (airports.Count < 2) return;
		var enemies = game.players.Where(p => p != player && !p.isBarbarians && PlayerRelationship.AtWar(player, p))
			.SelectMany(p => p.cities).Select(c => c.location).Where(player.tileKnowledge.isTileKnown).ToList();
		var needs = airports.ToDictionary(c => c, c => Need(player, c, enemies));
		foreach (City target in airports.Where(c => needs[c] >= 2 && Guards(player, c).Count < FullGarrison)
				.OrderByDescending(c => needs[c]).ThenBy(c => Guards(player, c).Count)) {
			bool defend = needs[target] != 3;
			var passenger = airports.Where(c => needs[c] == 0)
				// A march of a turn or two needs no airplane.
				.Where(c => c.location.continent != target.location.continent || c.location.DistanceTo(target.location) > FrontRange)
				.Select(c => Spare(player, c, assigned, u => u.CanAirliftTo(target.location))
					.MaxBy(u => defend ? u.unitType.defense : u.unitType.attack))
				.Where(u => u != null)
				.MaxBy(u => defend ? u.unitType.defense : u.unitType.attack);
			if (passenger == null) continue;
			log.Information($"{player} airlifts {passenger} to {target}");
			PlayerAI.AssignForTurn(passenger, assigned);
			passenger.Airlift(target.location);
		}
	}

	// Those a town can do without: it keeps its best defender and another.
	private static IEnumerable<MapUnit> Spare(Player player, City city, HashSet<MapUnit> assigned, System.Func<MapUnit, bool> can) {
		var guards = Guards(player, city);
		if (guards.Count <= 2 || city.location.unitsOnTile.Any(u => u.owner == player && u.unitType.isSettler)) return [];
		var best = guards.MaxBy(u => u.DefensiveValue(null));
		return guards.Where(u => u != best && GarrisonAI.Regular(u.unitType) && LandWarAI.CanMobilize(u)
			&& !assigned.Contains(u) && u.hitPointsRemaining == u.maxHitPoints && can(u));
	}

	private static void Airdrop(Player player, HashSet<MapUnit> assigned, GameData game) {
		// Two drops never go to the same target.
		var taken = player.units.Select(u => (u.currentAI as ParatroopAI)?.target).Where(t => t != null).ToHashSet();
		foreach (MapUnit jumper in player.units.Where(u => Raider(u.unitType)
				&& !assigned.Contains(u) && u.location.cityAtTile?.owner == player).ToList()) {
			City home = jumper.location.cityAtTile;
			if (GarrisonAI.AtRisk(home)) continue;
			List<MapUnit> troops;
			if (jumper.IsAirUnit()) {
				if (!jumper.CanFlyMission()) continue;
				troops = jumper.Paratroops();
				if (troops.Count == 0) {
					troops = Spare(player, home, assigned, u => u.movementPoints.canMove && u.GetTransportsToBoard(u.location).Contains(jumper))
						.OrderByDescending(u => u.unitType.attack).Take(System.Math.Min(jumper.FreeCapacity(), Guards(player, home).Count - 2)).ToList();
				}
			} else {
				troops = Spare(player, home, assigned, u => u == jumper && u.CanAirdrop()).ToList();
			}
			if (troops.Count == 0) continue;
			var plan = Landings(player, jumper, troops[0], game).FirstOrDefault(l => !taken.Contains(l.target));
			if (plan.landing == null) continue;

			// Look before boarding: nobody waits aboard for a drop that fails.
			if (jumper.IsAirUnit()) {
				foreach (MapUnit trooper in troops.Where(u => !u.IsLoaded())) trooper.BoardTransport(jumper);
			}
			if (!jumper.CanAirdropTo(plan.landing)) continue;
			log.Information($"{player} drops {troops.Count} units at {plan.landing} for {plan.target}");
			taken.Add(plan.target);
			foreach (MapUnit unit in troops.Append(jumper).Distinct()) PlayerAI.AssignForTurn(unit, assigned);
			jumper.Airdrop(plan.landing);
			foreach (MapUnit trooper in troops.Where(player.units.Contains)) trooper.currentAI = new ParatroopAI(plan.target);
		}
	}

	private static bool AtWar(Player player, Player other) =>
		other != null && !other.isBarbarians && PlayerRelationship.AtWar(player, other);

	internal static bool SeenEmpty(Player player, Tile city) =>
		player.tileKnowledge.isActiveTile(city) && !city.UnitsVisibleTo(player).Any(u => u.owner != player && u.CanDefendOnLand());

	// Where to land, and what for. Only ground in sight, with no visible
	// enemy near enough to fall on the troops before they can move.
	internal static IEnumerable<(Tile landing, Tile target)> Landings(Player player, MapUnit jumper, MapUnit trooper, GameData game) {
		int range = jumper.unitType.operationalRange;
		bool Quiet(Tile t) => player.tileKnowledge.isActiveTile(t) && !t.IsImpassableTo(trooper.unitType)
			&& t.neighbors.Values.Append(t).All(n => !Tile.IsTileValid(n)
				|| !n.UnitsVisibleTo(player).Any(u => AtWar(player, u.owner) && u.CanAttack()));
		bool Reachable(Tile t) => Tile.IsTileValid(t) && t.IsLand() && !t.HasCity()
			&& t.DistanceTo(jumper.location) <= range && player.tileKnowledge.isTileKnown(t)
			&& !t.unitsOnTile.Any(u => u.owner != player && u.IsVisibleTo(player)) && Quiet(t)
			// Peaceful neighbours' land is not ours to drop on.
			&& (t.OwningPlayer() == null || t.OwningPlayer() == player || AtWar(player, t.OwningPlayer()));

		var towns = game.players.Where(p => AtWar(player, p)).SelectMany(p => p.cities)
			.Where(c => trooper.unitType.attack > 0 && c.location.DistanceTo(jumper.location) <= range + 1 && SeenEmpty(player, c.location))
			.OrderByDescending(c => c.id == player.campaign?.Objective).ThenByDescending(c => c.IsCapital())
			.ThenByDescending(c => c.residents.Count);
		foreach (City town in towns) {
			Tile landing = town.location.neighbors.Values.Where(Reachable)
				.OrderByDescending(t => t.overlayTerrainType.defenseBonus.amount).FirstOrDefault();
			if (landing != null) yield return (landing, town.location);
		}

		if (!trooper.unitType.actions.Contains(UnitAction.Pillage)) yield break;
		foreach (Tile supply in player.tileKnowledge.knownTiles
				.Where(t => t.DistanceTo(jumper.location) <= range && t.Resource?.Category == ResourceCategory.STRATEGIC
					&& player.KnowsAboutResource(t.Resource) && AtWar(player, t.OwningPlayer())
					&& t.IsRoaded() && !t.neighbors.Values.Any(n => n.HasCity()) && Reachable(t))
				.OrderByDescending(t => t.overlayTerrainType.defenseBonus.amount).ToList()) {
			yield return (supply, supply);
		}
	}
}
