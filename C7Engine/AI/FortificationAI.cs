using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI.UnitAI;
using C7Engine.Pathing;
using C7GameData;
using C7GameData.AIData;
using Serilog;

namespace C7Engine.AI;

// Military works of an AI: a fortress or a barricade in front of a town near
// the enemy, with a garrison from that town; a radar tower behind it; and an
// airfield where our bombers can't reach their target from any of our towns.
//
// Ours, all of it: Civ3's sources say what the works do (see Installations and
// Airfields), not when its AI builds them. The AI sees only cities and units
// the player knows of.
internal static class FortificationAI {
	private static readonly ILogger log = Log.ForContext(typeof(FortificationAI));

	// How near an enemy city makes one of ours a front town.
	private const int FrontRange = 8;
	// How far a worker goes for such a job.
	private const int WorkerRange = 10;
	// An airfield must be near enough to our towns to be defended.
	private const int AirfieldRange = 5;

	private readonly record struct Front(City Home, Tile Enemy);

	private static bool Hostile(Player player, Player other, GameData game) =>
		other != player && !other.isBarbarians && !other.defeated && player.playerRelationships.ContainsKey(other.id)
		&& (PlayerRelationship.AtWar(player, other) || player.campaign?.Enemy == other.id
			|| Attitude.Of(player, other, game) == Attitude.Band.Furious);

	private static List<Tile> KnownCities(Player player, GameData game) =>
		game.players.Where(p => Hostile(player, p, game)).SelectMany(p => p.cities).Select(c => c.location)
			.Where(player.tileKnowledge.isTileKnown).ToList();

	// Our towns a hostile city can march on, the most threatened first.
	private static List<Front> Fronts(Player player, GameData game) {
		var hostile = KnownCities(player, game);
		if (hostile.Count == 0) return [];
		return player.cities
			.Select(c => new Front(c, hostile.Where(t => t.continent == c.location.continent
				&& t.DistanceTo(c.location) <= FrontRange).MinBy(t => t.DistanceTo(c.location))))
			.Where(f => f.Enemy != null)
			.OrderBy(f => f.Enemy.DistanceTo(f.Home.location))
			.ToList();
	}

	internal static bool IsMilitary(Terraform job) => job != null && (job.BuildsFortification() || job.BuildsRadarTower() || job.BuildsAirfield());

	internal static bool Safe(Player player, Tile tile) => !tile.GetTilesWithinRankDistance(2).Any(t => Tile.IsTileValid(t)
		&& player.tileKnowledge.isActiveTile(t)
		&& t.UnitsVisibleTo(player).Any(u => PlayerRelationship.AtWar(player, u.owner) && u.CanAttack()));

	// The squares in front of the town where a fortification bars the way.
	private static IEnumerable<Tile> Approaches(Player player, Front front) =>
		front.Home.location.neighbors.Values.Where(t => Tile.IsTileValid(t) && t.IsLand() && !t.HasCity()
			&& t.OwningPlayer() == player && t.DistanceTo(front.Enemy) < front.Home.location.DistanceTo(front.Enemy));

	private static IEnumerable<MapUnit> Guards(Player player, Tile tile) =>
		tile.unitsOnTile.Where(u => u.owner == player && !u.IsLoaded() && u.CanDefendOnLand());

	// The town keeps two defenders of its own.
	private static bool CanSpareGuard(Player player, City home) => Guards(player, home.location).Count() > 2;

	// A job for the worker, or null. One worker at a time on each kind.
	internal static WorkerAIData Plan(MapUnit worker, Player player, HashSet<Tile> reserved, GameData game) {
		if (player.isHuman || player.isBarbarians) return null;
		var jobs = worker.unitType.terraformActions.Where(j => IsMilitary(j) && player.HasTech(j.RequiredTech)
			&& !BeingDone(j, worker)).ToList();
		if (jobs.Count == 0) return null;

		// Radar towers and airfields use up their builder.
		int workers = player.units.Count(u => u.unitType.isWorker);
		bool spare = workers >= 3 && workers * 2 > player.cities.Count;
		if (spare && jobs.Find(Airfields.BuildsAirfield) is Terraform airfield
				&& Go(worker, airfield, AirfieldSites(worker, player, airfield, game), reserved) is { } runway)
			return runway;

		var fronts = Fronts(player, game);
		if (fronts.Count == 0) return null;
		if (spare && jobs.Find(Installations.BuildsRadarTower) is Terraform radar
				&& Go(worker, radar, RadarSites(worker, player, radar, fronts), reserved) is { } tower)
			return tower;

		// The better work first: a barricade goes on top of a fortress.
		foreach (var fort in jobs.Where(j => j.BuildsFortification()).OrderByDescending(j => j.Improvement.upgradesFrom != null)) {
			if (Go(worker, fort, FortSites(worker, player, fort, fronts), reserved) is { } wall)
				return wall;
		}
		return null;
	}

	private static bool BeingDone(Terraform job, MapUnit worker) => worker.owner.units.Any(u => u != worker && u.unitType.isWorker
		&& (u.WorkerJob ?? (u.currentAI as WorkerAI)?.PlannedJob) is Terraform other && other.Improvement?.layer == job.Improvement.layer
		&& (other == job || (other.BuildsFortification() && job.BuildsFortification())));

	private static WorkerAIData Go(MapUnit worker, Terraform job, IEnumerable<Tile> sites, HashSet<Tile> reserved) {
		foreach (Tile site in sites.Where(t => !reserved.Contains(t)).Take(3)) {
			var path = site == worker.location ? TilePath.EmptyPath(site)
				: PathingAlgorithmChooser.GetAlgorithm(worker).PathFrom(worker.location, site, worker);
			if (site != worker.location && path.PathLength() <= 0) continue;
			log.Information($"{worker} goes to build {job.Name} at {site}");
			return new() { workerMove = job, destination = site, pathToDestination = path };
		}
		return null;
	}

	private static bool Buildable(MapUnit worker, Player player, Terraform job, Tile tile) =>
		tile.continent == worker.location.continent && tile.DistanceTo(worker.location) <= WorkerRange
		&& worker.CanPerformTerraformAction(job, tile) && !tile.unitsOnTile.Any(u => u.owner != player) && Safe(player, tile);

	// One fortification a town, on the best ground, and only if the town can
	// man it: an empty one would shelter the enemy.
	private static IEnumerable<Tile> FortSites(MapUnit worker, Player player, Terraform fort, List<Front> fronts) {
		foreach (Front front in fronts) {
			var approaches = Approaches(player, front).ToList();
			Tile built = approaches.Find(t => t.HasFortress);
			if (built == null ? !CanSpareGuard(player, front.Home)
					: !Guards(player, built).Any() && !CanSpareGuard(player, front.Home)) continue;
			var sites = built != null ? [built] : approaches;
			Tile best = sites.Where(t => Buildable(worker, player, fort, t))
				.OrderByDescending(t => t.overlayTerrainType.defenseBonus.amount)
				.ThenByDescending(t => t.Resource.Category == ResourceCategory.STRATEGIC)
				.ThenByDescending(t => t.IsRoaded())
				.ThenBy(t => t.DistanceTo(front.Enemy))
				.FirstOrDefault();
			if (best != null) yield return best;
		}
	}

	// Two squares around a tower are covered: as many front towns as we can,
	// from the side away from the enemy.
	private static IEnumerable<Tile> RadarSites(MapUnit worker, Player player, Terraform radar, List<Front> fronts) {
		var uncovered = fronts.Where(f => !Installations.UnderRadar(player, f.Home.location)).ToList();
		foreach (Front front in uncovered) {
			Tile best = front.Home.location.GetTilesWithinTileSquare(Installations.RadarTowerRange)
				.Where(t => Tile.IsTileValid(t) && t.OwningPlayer() == player && Buildable(worker, player, radar, t))
				.OrderByDescending(t => uncovered.Count(f => t.GetTilesWithinTileSquare(Installations.RadarTowerRange).Contains(f.Home.location)))
				.ThenByDescending(t => t.DistanceTo(front.Enemy))
				.FirstOrDefault();
			if (best != null) yield return best;
		}
	}

	// Only for a strike force that has a target and no base within reach.
	private static IEnumerable<Tile> AirfieldSites(MapUnit worker, Player player, Terraform airfield, GameData game) {
		var bombers = player.units.Where(u => ModernizationAI.Bomber(u.unitType) && !u.IsLoaded()).ToList();
		if (bombers.Count < 2) return [];
		var cities = KnownCities(player, game).Where(t => PlayerRelationship.AtWar(player, t.cityAtTile.owner)
			|| t.cityAtTile.id == player.campaign?.Objective).ToList();
		Tile target = cities.Find(t => t.cityAtTile.id == player.campaign?.Objective)
			?? cities.MinBy(t => player.cities.Min(c => c.location.DistanceTo(t)));
		if (target == null) return [];
		int range = bombers.Min(u => u.unitType.operationalRange);
		if (MapUnit.AirBases(player).Any(t => t.DistanceTo(target) <= range)) return [];
		int Home(Tile t) => player.cities.Min(c => c.location.DistanceTo(t));
		return player.tileKnowledge.knownTiles
			.Where(t => t.DistanceTo(target) <= range && Home(t) <= AirfieldRange && Buildable(worker, player, airfield, t))
			.OrderBy(Home).ThenByDescending(t => t.DistanceTo(target));
	}

	// Whether the unit garrisons a fortification and should stay: a healthy
	// defender, the only one there, while the town behind it is held too.
	internal static bool ShouldHold(MapUnit unit, Player player) {
		Tile here = unit.location;
		if (player.isHuman || !Tile.IsTileValid(here) || !here.HasFortress || here.HasCity() || !unit.CanDefendOnLand()
			|| unit.CombatHitPoints() * 2 <= unit.CombatMaxHitPoints()) {
			return false;
		}
		return !Guards(player, here).Any(u => u != unit && u.isFortified) && IsPost(player, here);
	}

	// A fortification in front of one of our front towns.
	internal static bool IsPost(Player player, Tile tile) => tile.HasFortress && tile.OwningPlayer() == player
		&& Fronts(player, EngineStorage.gameData).Any(f => Guards(player, f.Home.location).Any() && Approaches(player, f).Contains(tile));

	// Sends a guard from the town to each empty post.
	internal static void Man(Player player, HashSet<MapUnit> assigned, GameData game) {
		if (player.isHuman || player.isBarbarians) return;
		foreach (Front front in Fronts(player, game)) {
			Tile post = Approaches(player, front).FirstOrDefault(t => t.HasFortress);
			if (post == null || post.unitsOnTile.Count > 0 || !CanSpareGuard(player, front.Home) || !Safe(player, post)
				|| player.units.Any(u => u.currentAI is DefenderAI d && d.data.destination == post)) continue;
			var guards = Guards(player, front.Home.location).OrderByDescending(u => u.DefensiveValue(null)).ToList();
			// The best defender stays with the town, the next goes out.
			var guard = guards.Skip(1).FirstOrDefault(u => GarrisonAI.Regular(u.unitType) && LandWarAI.CanMobilize(u)
				&& !assigned.Contains(u) && u.movementPoints.canMove && u.hitPointsRemaining == u.maxHitPoints && u.CanEnter(post));
			if (guard == null) continue;
			var path = PathingAlgorithmChooser.GetAlgorithm(guard).PathFrom(guard.location, post, guard);
			if (path.PathLength() <= 0) continue;
			log.Information($"{guard} mans the fortification at {post}");
			guard.Wake();
			guard.currentAI = new DefenderAI(new() { destination = post, pathToDestination = path });
		}
	}

	internal static DefenderAI Hold(MapUnit unit) => new(DefenderAI.MakeAiDataForDefendInPlace(unit, unit.owner));
}
