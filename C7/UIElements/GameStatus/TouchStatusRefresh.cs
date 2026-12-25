using C7GameData;

// Keep the empire-wide commerce calculation out of the iPad frame loop.
// Local changes without a UI event (e.g. ongoing deals) still get a periodic refresh.
internal sealed class TouchStatusRefresh {
	private readonly record struct State(Player Player, int Turn, int Gold, int Cities, int Units,
		Government Government, int Science, int Luxury, ID Research, int Beakers, int Techs,
		int GoldenAgeEnds, int ScienceAgeEnds);

	private State previous;
	private double elapsed;

	internal void Invalidate() => previous = default;

	internal bool ShouldRefresh(Player player, int turn, double delta, bool resting = false) {
		var next = new State(player, turn, player.gold, player.cities.Count, player.units.Count,
			player.government, player.scienceRate, player.luxuryRate, player.currentlyResearchedTech,
			player.beakers, player.knownTechs.Count, player.goldenAgeEnds, player.scienceAgeEnds);
		elapsed += delta;
		if (elapsed < (resting ? 3 : 0.5) && previous == next) return false;
		previous = next;
		elapsed = 0;
		return true;
	}
}
