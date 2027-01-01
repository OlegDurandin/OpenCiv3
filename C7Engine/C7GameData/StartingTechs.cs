using System;
using System.Collections.Generic;
using System.Linq;
using C7GameData.Save;

namespace C7GameData;

// The technologies a civilization has when the game starts, as Conquests hands
// them out (Civ3Conquests.exe 0x568310 and 0x568809).
public static class StartingTechs {
	// `own` is the scenario's list for this player if it uses custom data, and
	// the civilization's own free technologies otherwise: never both. Missing
	// prerequisites don't matter. Everyone starts in the first era and gets
	// only the technologies of the eras reached; the others wait for theirs.
	// `initialEra` is the scenario's era, whose predecessors are known in full.
	public static void Give(SavePlayer player, IEnumerable<ID> own, List<SaveTech> techs, bool scientific, int initialEra = 0) {
		Dictionary<ID, SaveTech> byId = techs.ToDictionary(t => t.id);
		List<ID> pending = own.Where(byId.ContainsKey).Distinct().ToList();
		player.knownTechs.Clear();
		player.freeTechsRemaining = 0;
		player.hasScientificAdvanceDue = false;
		player.eraCivilopediaName = EraUtils.ANCIENT_TIMES_CVLPD;
		Learn(era => era <= 0);
		Advance();
		if (initialEra > 0) {
			foreach (SaveTech tech in techs) {
				int era = EraUtils.GetEraIndex(tech.EraCivilopediaName);
				if (era >= 0 && era < initialEra) player.knownTechs.Add(tech.id);
			}
			Advance();
		}
		player.laterStartingTechs = pending.Where(id => !player.knownTechs.Contains(id)).ToList();

		void Learn(Func<int, bool> reached) {
			player.knownTechs.UnionWith(pending.Where(id => reached(EraUtils.GetEraIndex(byId[id].EraCivilopediaName))));
		}

		void Advance() {
			int era;
			while ((era = EraUtils.GetEraIndex(player.eraCivilopediaName)) < 3
					&& IsEraComplete(techs, era, t => EraUtils.GetEraIndex(t.EraCivilopediaName), t => t.RequiredForEraAdvancement,
						t => t.Prerequisites.Where(byId.ContainsKey).Select(id => byId[id]), t => player.knownTechs.Contains(t.id))) {
				era++;
				player.eraCivilopediaName = EraUtils.EraIndexToEra(era);
				Learn(e => e == era);
				// Earlier eras are known in full, so only the last one counts.
				player.hasScientificAdvanceDue = scientific;
			}
		}
	}

	// The advance a scientific civilization gets on entering an era: any of the
	// era's own technologies it could research, at random (0x55e420). Null when
	// there is none, and the advance is lost.
	internal static Tech ScientificAdvance(IEnumerable<Tech> techs, int era, HashSet<ID> known, Random rng) {
		List<Tech> open = techs.Where(t => EraUtils.GetEraIndex(t.EraCivilopediaName) == era && !known.Contains(t.id)
			&& t.Prerequisites.All(p => known.Contains(p.id))).ToList();
		return open.Count == 0 ? null : open[rng.Next(open.Count)];
	}

	// Whether nothing in this era or before it keeps a player from the next one
	// (0x561640). A required technology that can't be learned, because a hidden
	// one leads to it, doesn't.
	internal static bool IsEraComplete<T>(IEnumerable<T> techs, int era, Func<T, int> eraOf, Func<T, bool> required,
			Func<T, IEnumerable<T>> prerequisites, Func<T, bool> known) {
		return !techs.Any(t => eraOf(t) >= 0 && eraOf(t) <= era && required(t) && !known(t) && Reachable(t));

		bool Reachable(T tech) => known(tech) || eraOf(tech) >= 0 && prerequisites(tech).All(Reachable);
	}
}
