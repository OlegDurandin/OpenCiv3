using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// What the advisors tell the player about the world, in the words of the
// game's script.txt: a wonder made obsolete (SUMMARY_WONDER_OBSOLETE), a
// resource lost (LOSTGOOD), rivals at work on a great wonder
// (SUMMARY_TRAVELERS_REPORT) or done with it (WONDERPRODUCE), and the last
// year (RETIREWARNING).
//
// Ours: rivals are those we have met; the end is announced ten turns ahead
// too; after loading a game the first turn only takes stock, so nothing
// already known is told again.
public static class WorldNews {
	public const int EarlyWarning = 10;

	private static Tile Home(Player player) =>
		(player.cities.Find(c => c.IsCapital()) ?? player.cities.FirstOrDefault())?.location ?? player.units.FirstOrDefault()?.location;

	private static void Tell(Player player, string text) {
		if (Home(player) is Tile home) new MsgShowTemporaryPopup(player.id, text, home).send();
	}

	public static void DoTurn(GameData gameData) {
		int left = gameData.victories.Any(v => v is TimeLimitVictory) ? gameData.timeOptions.turnLimit - gameData.turn : 0;
		foreach (Player player in gameData.players.Where(p => p.isHuman && !p.defeated)) {
			ReportWonders(gameData, player);
			ReportSupplies(gameData, player);
			if (left is 1 or EarlyWarning) new MsgFinalYears(player.id, left).send();
		}
	}

	private static void ReportWonders(GameData gameData, Player player) {
		var projects = gameData.GetKnownRivals(player).Where(r => !r.isBarbarians && !r.defeated)
			.SelectMany(r => r.cities).Where(c => c.itemBeingProduced is Building b && b.IsGreatWonder())
			.Select(c => (c.owner, wonder: (Building)c.itemBeingProduced)).Distinct().ToList();
		var before = player.rivalWonders;
		player.rivalWonders = projects.Select(p => (p.owner.id, p.wonder.name)).ToHashSet();
		if (before == null || Home(player) is not Tile home) return;
		foreach (var (rival, wonder) in projects.Where(p => !before.Contains((p.owner.id, p.wonder.name)))) {
			new MsgWonderStarted(player.id, Translation.TrFormat("The {0} are building {1}.",
				Translation.Tr(rival.civilization.noun, Translation.NounContext), Translation.Tr(wonder.name)), home).send();
		}
	}

	private static void ReportSupplies(GameData gameData, Player player) {
		City capital = player.cities.Find(c => c.IsCapital());
		if (capital == null) {
			player.knownSupplies = null;
			return;
		}
		var now = capital.GetLuxuries(gameData).Keys.Concat(capital.GetStrategicResources(gameData).Keys).ToHashSet();
		var before = player.knownSupplies;
		player.knownSupplies = now;
		foreach (Resource lost in (before ?? []).Where(r => !now.Contains(r)))
			Tell(player, Translation.TrFormat("We have lost our supply of {0}!", Translation.Tr(lost.Name)));
	}

	public static void OnWonderBuilt(GameData gameData, City city, Building wonder) {
		foreach (Player player in gameData.players.Where(p => p.isHuman && p != city.owner && p.playerRelationships.ContainsKey(city.owner.id)))
			Tell(player, Translation.TrFormat("Rumor has it that {0}, a city of the {1}, has completed {2}!",
				city.name, Translation.Tr(city.owner.civilization.noun, Translation.NounContext), Translation.Tr(wonder.name)));
	}

	public static void OnTechLearned(Player player, Tech tech) {
		if (!player.isHuman) return;
		foreach (var (city, wonder) in player.cities.SelectMany(c => c.constructed_buildings.Select(b => (c, b.building)))
				.Where(b => b.building.renderedObsoleteBy == tech && (b.building.IsGreatWonder() || b.building.isSmallWonder)).ToList())
			new MsgShowTemporaryPopup(player.id, Translation.TrFormat("The discovery of {0} makes {1} obsolete.",
				Translation.Tr(tech.Name), Translation.Tr(wonder.name)), city.location).send();
	}
}
