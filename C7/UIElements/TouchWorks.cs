using C7Engine;
using C7GameData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

// Plans belong to one open game. Only the engine's normal moves and
// current tile jobs enter a save, never an unrestricted worker automation.
internal sealed class TouchWorks {
	internal record Route(City City, Tile[] Steps, Tile[] Sites, bool Area);
	internal record Order(Player Owner, MapUnit[] Crew, Terraform Job, Route Route);
	private sealed class Project(Order order) {
		internal readonly Order Order = order;
		internal int Index;
		internal int LastTurn = -1;
		internal bool Working;
	}
	private readonly List<Project> projects = [];
	internal bool HasProjects => projects.Count > 0;

	internal Order Active(MapUnit unit) => projects.Find(p => p.Order.Crew.Contains(unit))?.Order;
	internal bool Ready(Player owner, MapUnit unit) => unit.unitType.isWorker && TouchRoster.Listed(owner, unit)
		&& TouchForces.Available(unit) && !unit.isFortified && Active(unit) == null;

	internal static bool SharedJob(Terraform job) => job.UIAction is C7Action.UnitBuildRoad or C7Action.UnitBuildRailroad
		or C7Action.UnitIrrigate or C7Action.UnitBuildMine or C7Action.UnitClearDamage;

	internal static int Turns(Tile site, MapUnit[] crew, Terraform job) {
		var working = site.unitsOnTile.Where(u => u.WorkerJob == job);
		float remaining = site.overlayTerrainType.movementCost * job.TurnsToComplete - working.Sum(u => u.WorkerProgressTowardsJob);
		float speed = working.Concat(crew).Distinct().Sum(u => u.workerSpeed());
		return speed > 0 ? Math.Max(1, (int)Math.Ceiling(remaining / speed)) : 0;
	}

	private static bool Open(Player owner, Tile tile, MapUnit[] crew) =>
		Tile.IsTileValid(tile) && owner.HasExploredTile(tile) && tile.IsLand()
		&& (tile.OwningPlayer() == null || tile.OwningPlayer() == owner)
		&& (!tile.HasCity() || tile.cityAtTile.owner == owner)
		&& (!owner.tileKnowledge.isActiveTile(tile) || (!tile.HasBarbarianCamp()
			&& !tile.UnitsVisibleTo(owner).Any(u => u.owner != owner)))
		&& crew.All(u => !tile.IsImpassableTo(u.unitType));

	private static bool Gap(Tile tile) => !tile.HasCity() && !tile.IsRoaded();
	private static bool CanBuild(Tile tile, MapUnit[] crew, Terraform job) =>
		!tile.unitsOnTile.Any(u => u.WorkerJob != null && u.WorkerJob != job)
		&& crew.All(u => u.CanPerformTerraformAction(job, tile));

	// One search for all destinations. Prefer existing roads, then cheaper
	// construction and finally shorter routes. Each tile has a fixed entry cost.
	internal static IEnumerable<Route> Roads(Player owner, Tile start, MapUnit[] crew, Terraform road) {
		if (crew.Length == 0 || !road.ProvidesRoad() || !Open(owner, start, crew)
				|| (Gap(start) && !CanBuild(start, crew, road))) yield break;
		var parent = new Dictionary<Tile, Tile> { [start] = null };
		var queue = new PriorityQueue<Tile, (int work, int length, int order)>();
		queue.Enqueue(start, (0, 0, 0));
		int remaining = owner.cities.Count;
		while (remaining > 0 && queue.TryDequeue(out var here, out var cost)) {
			if (here.HasCity()) {
				remaining--;
				var path = new List<Tile>();
				for (var t = here; t != null; t = parent[t]) path.Add(t);
				path.Reverse();
				var sites = path.Where(Gap).ToArray();
				if (sites.Length > 0) yield return new(here.cityAtTile, path.ToArray(), sites, false);
			}
			foreach (var next in here.neighbors.Values) {
				if (!Tile.IsTileValid(next) || parent.ContainsKey(next) || !Open(owner, next, crew)) continue;
				if (Gap(next) && !CanBuild(next, crew, road)) continue;
				parent.Add(next, here);
				queue.Enqueue(next, (cost.work + (Gap(next) ? Math.Max(1, next.overlayTerrainType.movementCost) : 0),
					cost.length + 1, parent.Count));
			}
		}
	}

	// A finite tour of owned squares around the starting city. Do not
	// expand the plan if borders grow or new areas become visible.
	internal static Route District(City city, MapUnit[] crew, Terraform road) {
		if (city == null || crew.Length == 0 || !road.ProvidesRoad()) return null;
		var area = city.GetTilesWithinBorders().Where(t => Tile.IsTileValid(t) && t.OwningPlayer() == city.owner
			&& Open(city.owner, t, crew) && (!Gap(t) || CanBuild(t, crew, road))).ToHashSet();
		var steps = new List<Tile>();
		var sites = new List<Tile>();
		void Visit(Tile tile) {
			area.Remove(tile);
			steps.Add(tile);
			if (Gap(tile)) sites.Add(tile);
			foreach (var neighbor in tile.neighbors.Values) {
				if (!area.Contains(neighbor)) continue;
				Visit(neighbor);
				steps.Add(tile);
			}
		}
		Visit(city.location);
		return sites.Count == 0 ? null : new(city, steps.ToArray(), sites.ToArray(), true);
	}

	internal async Task<bool> Start(GameData data, int turn, Player owner, MapUnit[] crew, Tile from, Terraform job, Route route = null) {
		if (data.turn != turn || crew.Length == 0 || crew.Distinct().Count() != crew.Length || !SharedJob(job)
				|| crew.Any(u => !Ready(owner, u) || !owner.units.Contains(u) || u.location != from || !from.unitsOnTile.Contains(u)))
			return false;
		if (route == null) {
			if (!CanBuild(from, crew, job)) return false;
			Assign(from, crew, job);
			return true;
		}
		if (!job.ProvidesRoad() || route.Steps.FirstOrDefault() != from || route.Sites.Length == 0
				|| !route.Sites.SequenceEqual(route.Steps.Where(Gap).Distinct())
				|| route.Sites.Any(t => !CanBuild(t, crew, job)) || !Valid(owner, route, crew)) return false;
		var project = new Project(new(owner, crew, job, route));
		projects.Add(project);
		return await Advance(project, turn);
	}

	private static bool Valid(Player owner, Route route, MapUnit[] crew) =>
		route.City.owner == owner && route.City.location.cityAtTile == route.City
		&& route.Steps.All(t => Open(owner, t, crew) && (!route.Area || t.OwningPlayer() == owner));

	private static void Assign(Tile tile, MapUnit[] crew, Terraform job) {
		foreach (var unit in crew) {
			// Earlier workers may already have completed the job this turn.
			if (!unit.CanPerformTerraformAction(job, tile)) break;
			unit.PerformTerraformAction(job);
		}
	}

	internal void Cancel(Order order) => projects.RemoveAll(p => p.Order == order);

	internal async Task Continue(int turn, Action<Tile> interrupted = null) {
		foreach (var project in projects.ToArray())
			if (projects.Contains(project) && project.LastTurn < turn && !await Advance(project, turn))
				interrupted?.Invoke(project.Order.Route.Steps[project.Index]);
	}

	private async Task<bool> Advance(Project project, int turn) {
		var (owner, crew, job, route) = project.Order;
		var steps = route.Steps;
		bool Finish(bool success) {
			projects.Remove(project);
			return success;
		}
		project.LastTurn = turn;
		if (crew.Any(u => !TouchRoster.Listed(owner, u) || !owner.units.Contains(u) || u.location != steps[project.Index]
				|| u.IsLoaded() || u.isAutomated || u.IsOnSentry || u.isFortified || u.path?.PathLength() > 0
				|| (u.WorkerJob != null && u.WorkerJob != job)) || !Valid(owner, route, crew)) return Finish(false);
		if (project.Working && Gap(steps[project.Index])) {
			if (crew.Any(u => u.WorkerJob != job)) return Finish(false);
			return true;
		}
		project.Working = false;
		if (!route.Sites.Any(Gap)) return Finish(true);
		while (crew.All(u => u.movementPoints.canMove)) {
			var here = steps[project.Index];
			if (Gap(here)) {
				if (!route.Sites.Contains(here) || !CanBuild(here, crew, job)) return Finish(false);
				Assign(here, crew, job);
				project.Working = true;
				if (!route.Sites.Any(Gap)) return Finish(true);
				return true;
			}
			if (project.Index + 1 >= steps.Length) return Finish(false);
			var next = steps[project.Index + 1];
			if (!here.neighbors.ContainsValue(next) || !owner.tileKnowledge.isActiveTile(next)
					|| !Open(owner, next, crew) || crew.Any(u => !u.CanEnterPeacefully(next, out var intent)
						|| intent != MapUnit.Intent.MoveFreely)) return Finish(false);
			foreach (var u in crew)
				if (!projects.Contains(project) || !await u.Move(here.DirectionTo(next)) || u.location != next) return Finish(false);
			project.Index++;
		}
		return true;
	}
}
