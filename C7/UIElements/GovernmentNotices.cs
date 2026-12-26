using C7GameData;
using System.Collections.Generic;
using System.Linq;

// Track discoveries, not turns. Loading a save must not replay every
// government unlocked so far, and a trade can teach several advances at once.
internal sealed class GovernmentNotices {
	private readonly HashSet<ID> known;
	internal GovernmentNotices(Player player) => known = new(player.knownTechs);

	internal bool Changed(Player player) => known.Count != player.knownTechs.Count;

	internal Government[] Collect(GameData data, Player player) {
		if (!Changed(player)) return [];
		var unlocked = data.governments.Where(g => !g.transitionType && g != player.government
			&& g.prerequisiteTech != null && !known.Contains(g.prerequisiteTech) && player.HasTech(g.prerequisiteTech)).ToArray();
		known.Clear();
		known.UnionWith(player.knownTechs);
		return player.government.transitionType || data.observerMode || player.cities.Count == 0 ? [] : unlocked;
	}

	internal static bool MustChoose(GameData data, Player player) =>
		player.government.transitionType && data.turn >= player.inAnarchyUntilTurn;

	internal static Government[] Alternatives(GameData data, Player player) =>
		player.GetAvailableGovernments(data).Where(g => g != player.government).ToArray();

	internal static bool CanStart(GameData data, Player player) =>
		!data.observerMode && player.cities.Count > 0 && !player.government.transitionType
		&& data.governments.Any(g => g.transitionType) && Alternatives(data, player).Length > 0;
}
