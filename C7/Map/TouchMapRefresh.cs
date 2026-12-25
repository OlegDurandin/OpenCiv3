using C7GameData;
using System.Collections.Generic;

namespace C7.Map;

// Godot retains draw commands when only a canvas item's transform changes.
// Keep a single visible tile window for all the map layers on iPad.
internal sealed class TouchMapRefresh {
	internal readonly record struct Window(int Left, int Top, int Right, int Bottom, int Known, bool Reveal);
	internal readonly record struct Changes(bool Window, bool Terrain, bool Fog, bool Assignments);
	private readonly HashSet<Tile> active = [];
	private Window? previous;
	private (int Turn, int Cities, int Techs, bool Grid, bool Coordinates) terrain;
	private Tile inspection;
	private bool showingCity;
	private double remaining;
	private double cityRemaining;
	internal int CityRevision { get; private set; }

	internal void Invalidate() => remaining = cityRemaining = 0;
	internal void InvalidateCity() => cityRemaining = 0;

	// GetEdgeNeighbors builds a list and a copy. Large forest and marsh
	// sprites require all four edges, including at the map boundary.
	internal static bool HasFourFlatEdges(Tile tile) =>
		tile.neighbors.TryGetValue(TileDirection.NORTHEAST, out var ne) && ne.IsFlatLand()
		&& tile.neighbors.TryGetValue(TileDirection.NORTHWEST, out var nw) && nw.IsFlatLand()
		&& tile.neighbors.TryGetValue(TileDirection.SOUTHEAST, out var se) && se.IsFlatLand()
		&& tile.neighbors.TryGetValue(TileDirection.SOUTHWEST, out var sw) && sw.IsFlatLand();

	// A tied defender never replaces the first. Only skip identical
	// garrison comparisons after selection and animation priority checks.
	internal static bool SameDefense(MapUnit a, MapUnit b) =>
		a == b || (a.owner == b.owner && a.unitType == b.unitType && a.location == b.location
			&& a.hitPointsRemaining == b.hitPointsRemaining && a.isFortified == b.isFortified
			&& a.loadedOnUnitId == null && b.loadedOnUnitId == null && !a.IsArmy());

	internal Changes Update(Window window, GameData data, Player player, bool grid, Tile inspected, bool city, double delta) {
		bool moved = previous != window;
		previous = window;
		var next = (data.turn, data.cities.Count, player.knownTechs.Count, grid, data.showGridCoordinates);
		// Moving the camera changes positions, not city yields. Keep the
		// fallback independent of panning so a long gesture can't starve it.
		cityRemaining -= delta;
		bool cityChanged = city != showingCity;
		bool updateCities = cityRemaining <= 0 || terrain != next || cityChanged;
		if (updateCities) {
			CityRevision++;
			cityRemaining = 0.5;
		}
		remaining -= delta;
		// Workers can finish an improvement without a dedicated UI message.
		bool repaint = moved || terrain != next || remaining <= 0;
		if (repaint) {
			remaining = 0.5;
			terrain = next;
		}

		// Active squares can change without discovery or a change in count.
		// Never defer fog updates behind the terrain refresh interval.
		var visible = player.tileKnowledge.activeTiles;
		bool sight = !active.SetEquals(visible);
		if (sight) {
			active.Clear();
			active.UnionWith(visible);
		}
		// Clear the old assignment overlay once on exit. Moving a citizen
		// changes the yields but doesn't change the city's field of view.
		bool assignments = cityChanged || (city && (updateCities || repaint || sight));
		bool fog = sight || cityChanged || inspected != inspection || repaint;
		inspection = inspected;
		showingCity = city;
		return new(moved, repaint || sight, fog, assignments);
	}
}
