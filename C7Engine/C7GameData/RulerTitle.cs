using System;
using System.Linq;

namespace C7GameData;

public class RulerTitlePair {
	public string male;
	public string female;
}

// What the people call their ruler (the editor's ruler titles, up to four
// pairs a government: "Citizen", "Your Majesty"). Many pairs in the Civ3
// rules leave the feminine empty, where the masculine serves both.
//
// Ours: which of the pairs is used each time is random, Firaxis didn't say.
public static class RulerTitle {
	public static string For(Player player, Random random) {
		var titles = player?.government?.rulerTitles;
		if (titles == null || titles.Count == 0) return null;
		var pair = titles[random.Next(titles.Count)];
		bool woman = player.civilization?.leaderGender == Gender.Female;
		return new[] { woman ? pair.female : pair.male, pair.male, pair.female }.FirstOrDefault(t => !string.IsNullOrEmpty(t));
	}
}
