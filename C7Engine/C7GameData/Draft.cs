using System;
using System.Linq;
using C7Engine;
using static C7Engine.Translation;

namespace C7GameData;

// The draft: turning citizens into soldiers. What Civ3 does:
//
// - A civ that knows a tech the editor marks "Enables Conscription"
//   (Nationalism) may draft (Civilopedia, manual p.127).
// - Each city may draft up to its government's draft limit a turn: none in
//   Anarchy, one in a Republic or Democracy, two otherwise (BIQ GOVT; the
//   Civilopedia; per city, as the manual says and the SAV format keeps
//   "units drafted this turn" for each city; CivFanatics FAQ 170282).
// - Only a city of size 7 or more drafts (Civilopedia; the FAQ says 6), and
//   only its own people, not foreign citizens (FAQ).
// - Each draft costs one citizen and gives the best unit the city could
//   build of those the editor marks "Draft" (Spearman, Pikeman, Musketman,
//   Rifleman, Infantry, Mech Infantry and some unique units), as a
//   conscript (Civilopedia; FAQ: "depends on what technologies you have and
//   what resources are available").
// - Each drafted citizen keeps one citizen unhappy for 20 turns, the BIQ's
//   Turn Penalty for Each Drafted Citizen (editor help; FAQ).
// - It costs no shields and needs no war (FAQ).
//
// Ours: "best" is the highest defence, then attack, then cost; the drafted
// citizen is the last native one in the city's list.
public static class Draft {
	public static bool Known(GameData gameData, Player player) {
		return gameData.techs.Any(t => t.EnablesConscription && player.knownTechs.Contains(t.id));
	}

	public static int Limit(Player player) => player.government?.draftLimit ?? 0;

	// The unit the city would draft now, if any.
	public static UnitPrototype UnitFor(GameData gameData, City city) {
		return city.ListProductionOptions(gameData)
			.OfType<UnitPrototype>()
			.Where(u => u.draftable)
			.OrderByDescending(u => u.defense)
			.ThenByDescending(u => u.attack)
			.ThenByDescending(u => u.shieldCost)
			.FirstOrDefault();
	}

	private static CityResident Draftee(City city) {
		return city.residents.LastOrDefault(r => r.nationality == city.owner.civilization && !r.isResisting);
	}

	// Why the city may not draft now, or null if it may.
	public static string WhyNot(GameData gameData, City city) {
		if (!Known(gameData, city.owner)) {
			return Tr("We do not know how to draft citizens yet.");
		}
		if (Limit(city.owner) <= 0) {
			return Tr("Our government does not allow the draft.");
		}
		if (city.unitsDraftedThisTurn >= Limit(city.owner)) {
			return Tr("This city has drafted all it may this turn.");
		}
		if (city.residents.Count < gameData.rules.DraftMinimumCitySize) {
			return TrFormat("Only a city of size {0} or more may draft.", gameData.rules.DraftMinimumCitySize);
		}
		if (Draftee(city) == null) {
			return Tr("Only our own people may be drafted.");
		}
		if (UnitFor(gameData, city) == null) {
			return Tr("There is no unit to draft.");
		}
		return null;
	}

	public static bool CanDraft(GameData gameData, City city) => WhyNot(gameData, city) == null;

	// Drafts one citizen, returning the new unit, or null if the city may not.
	public static MapUnit DraftUnit(GameData gameData, City city) {
		if (!CanDraft(gameData, city)) {
			return null;
		}
		UnitPrototype proto = UnitFor(gameData, city);
		city.RemoveCitizen(Draftee(city));
		city.unitsDraftedThisTurn += 1;
		city.turnsOfUnhappinessDueToDrafting += gameData.rules.TurnPenaltyForEachDraftedCitizen;

		MapUnit unit = gameData.SpawnUnit(city.owner, proto, city.location);
		ExperienceLevel conscript = gameData.experienceLevels.OrderBy(e => e.baseHitPoints).First();
		unit.experienceLevel = conscript;
		unit.experienceLevelKey = conscript.key;
		unit.hitPointsRemaining = unit.maxHitPoints;

		city.RecalculateCitizenMoods(gameData);
		return unit;
	}
}
