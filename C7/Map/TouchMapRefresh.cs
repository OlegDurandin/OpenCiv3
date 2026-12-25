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

	internal void Invalidate() => remaining = 0;

	internal Changes Update(Window window, GameData data, Player player, bool grid, Tile inspected, bool city, double delta) {
		bool moved = previous != window;
		previous = window;
		var next = (data.turn, data.cities.Count, player.knownTechs.Count, grid, data.showGridCoordinates);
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
		bool assignments = city || showingCity;
		bool fog = moved || sight || assignments || inspected != inspection || repaint;
		inspection = inspected;
		showingCity = city;
		return new(moved, repaint || sight, fog, assignments);
	}
}
