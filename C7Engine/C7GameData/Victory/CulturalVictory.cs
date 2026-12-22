using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// Civ3's cultural victory. A civilization wins when one of its cities has
// 20,000 culture points, or when all its cities together have 100,000 and at
// least twice the culture of any other civilization (Civilopedia
// GCON_Victory, the CivFanatics FAQ and Civ3 wiki for the second
// condition). The editor's scenario properties hold both numbers
// (Rules.OneCityCultureWin, AllCitiesCultureWin). The civ total is for a
// standard map: Conquests gives 60,000 on a tiny map up to 160,000 on a huge
// one, a thousand points per square of map width, which we follow for any
// width.
public class CulturalVictory : IVictory {
	// The width of the standard map, for which AllCitiesCultureWin is given.
	public const int StandardMapWidth = 100;

	public string Header() => "Cultural";

	public static int CivCultureNeeded(GameData gameData) {
		int width = gameData.map?.numTilesWide ?? 0;
		int needed = gameData.rules.AllCitiesCultureWin;
		return width > 0 ? (int)((long)needed * width / StandardMapWidth) : needed;
	}

	private static IEnumerable<Player> Civs(GameData gameData) {
		return gameData.players.Where(p => !p.isBarbarians && !p.defeated);
	}

	public VictoryStatus Evaluate(Player player, GameData gameData) {
		return new VictoryStatus {
			Player = player,
			CityCulture = player.cities.Select(c => c.GetCulture()).DefaultIfEmpty(0).Max(),
			CityCultureNeeded = gameData.rules.OneCityCultureWin,
			CivCulture = CultureFlip.TotalCulture(player),
			CivCultureNeeded = CivCultureNeeded(gameData),
			StrongestRivalCulture = Civs(gameData).Where(p => p != player).Select(CultureFlip.TotalCulture).DefaultIfEmpty(0).Max(),
		};
	}

	public bool HasVictory(VictoryStatus status) {
		if (status.CityCultureNeeded > 0 && status.CityCulture >= status.CityCultureNeeded) {
			return true;
		}
		return status.CivCultureNeeded > 0
			&& status.CivCulture >= status.CivCultureNeeded
			&& status.CivCulture >= 2L * status.StrongestRivalCulture;
	}

	public IEnumerable<string[]> GenerateStatusRows(VictoryStatus status, List<VictoryStatus> rivalStatuses) {
		VictoryStatus topCity = rivalStatuses.OrderByDescending(r => r.CityCulture).FirstOrDefault();
		VictoryStatus topCiv = rivalStatuses.OrderByDescending(r => r.CivCulture).FirstOrDefault();
		yield return [
			"One city:",
			$"{status.CityCultureNeeded}",
			"Your best city:",
			$"{status.CityCulture}",
			topCity?.Player?.civilization?.name ?? "",
			topCity is null ? "" : $"{topCity.CityCulture}",
		];
		yield return [
			"Whole civilization:",
			$"{status.CivCultureNeeded}",
			"Your culture:",
			$"{status.CivCulture}",
			topCiv?.Player?.civilization?.name ?? "",
			topCiv is null ? "" : $"{topCiv.CivCulture}",
		];
		yield return ["...and twice the culture of any other civilization", "", "", "", "", ""];
	}
}
