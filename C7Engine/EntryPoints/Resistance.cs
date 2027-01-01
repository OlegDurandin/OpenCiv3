using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine.AI;
using C7GameData;
using Serilog;

namespace C7Engine {
	// Civ3's resistance and assimilation of conquered citizens.
	//
	// The numbers come from the BIQ, and the rules from Firaxis' account of
	// resistance (Mike B., relayed in "The Inner Workings of Resistance
	// Revealed" on CivFanatics) and the Civilopedia:
	//
	// - When a city is taken, each citizen whose civilization is at war with
	//   the conqueror may resist. The chance depends on that civilization's
	//   opinion of the conqueror's culture (Rules.CulturalOpinions: 40% if
	//   "in awe of" it, up to 90% if "disdainful of" it) and on the two
	//   governments (Government.resistanceModifiers, +-5%). Citizens of the
	//   conqueror's own nationality never resist.
	// - Resisters work no tile, eat nothing and have no mood. While a city has
	//   any it can't hurry production or celebrate, they count twice towards
	//   a culture flip, and they are the first to starve.
	// - Each turn, every land unit in the city that can attack or defend takes
	//   on one resister (times the "citizens quelled by military" of the
	//   owner's difficulty), who stops with the chance it doesn't keep resisting (the
	//   opinion's continued resistance chance with the same government
	//   modifier). Without war between the city's owner and the resisters'
	//   civilization, or if that civilization is gone, quelling always works.
	// - Each turn, each foreign citizen who isn't resisting takes on the city's
	//   nationality with the owner's government's assimilation chance (1% to
	//   4% in Civ3).
	public static class Resistance {
		private static ILogger log = Log.ForContext<City>();

		// The opinion that a civilization with culture `ofCulture` holds of a
		// civilization with culture `towardsCulture`. A civilization with no
		// culture is held in the lowest regard.
		public static CulturalOpinion Opinion(Rules rules, int ofCulture, int towardsCulture) {
			if (towardsCulture > 0) {
				foreach (CulturalOpinion opinion in rules.CulturalOpinions) {
					if ((long)towardsCulture * opinion.ratioDenominator >= (long)ofCulture * opinion.ratioNumerator) {
						return opinion;
					}
				}
			}
			return rules.CulturalOpinions.Last();
		}

		// The resisters' civilization still in the game, if any.
		private static Player HomeOf(CityResident resident, GameData gameData) {
			return gameData.players.Find(p => p.civilization == resident.nationality && !p.isBarbarians && !p.defeated);
		}

		// Civ3's "aggression against our mother country" is separate from
		// government war weariness. Model it as one point per foreign laborer.
		// Recompute on demand so peace, assimilation and defeat take effect
		// without a second timer or a saved copy of the diplomatic state.
		internal static int HomeCountryUnhappiness(City city, GameData gameData) =>
			city.residents.Count(r => r.IsLaborer && AtWarWithHome(r, city.owner, gameData));

		internal static bool AtWarWithHome(CityResident resident, Player ruler, GameData gameData) {
			if (resident.nationality == null || resident.nationality == ruler.civilization) return false;
			Player home = HomeOf(resident, gameData);
			return home != null && PlayerRelationship.AtWar(ruler, home);
		}

		private static int GovernmentModifier(Player ruler, Player resisters) {
			if (ruler.government == null || resisters.government == null) {
				return 0;
			}
			return ruler.government.resistanceModifiers.GetValueOrDefault(resisters.government.name, 0);
		}

		// The chance, in percent, that a citizen of `home` resists when `ruler`
		// takes its city.
		public static int InitialChance(Player ruler, Player home) {
			int ours = CultureFlip.TotalCulture(ruler);
			int theirs = CultureFlip.TotalCulture(home);
			return Opinion(ruler.rules, theirs, ours).initialResistanceChance + GovernmentModifier(ruler, home);
		}

		// The chance, in percent, that a resister from `home` keeps resisting
		// `ruler` this turn.
		public static int ContinuedChance(Player ruler, Player home) {
			int ours = CultureFlip.TotalCulture(ruler);
			int theirs = CultureFlip.TotalCulture(home);
			return Opinion(ruler.rules, theirs, ours).continuedResistanceChance + GovernmentModifier(ruler, home);
		}

		// Rolls for each citizen of a city that `conqueror` is about to take.
		// Call before the city changes hands, while the cultures of both
		// civilizations still count the city.
		public static void OnCityCaptured(City city, Player conqueror, GameData gameData) {
			foreach (CityResident resident in city.residents) {
				if (resident.isResisting || resident.nationality == conqueror.civilization) {
					continue;
				}
				Player home = HomeOf(resident, gameData);
				if (home == null || home == conqueror || !PlayerRelationship.AtWar(conqueror, home)) {
					continue;
				}
				if (GameData.rng.NextDouble() * 100 < InitialChance(conqueror, home)) {
					StartResisting(resident);
				}
			}
		}

		// Returning citizens resume work immediately. Other resisters still
		// require a garrison even when their homeland is at peace.
		internal static void OnOwnerChanged(City city, GameData game) {
			foreach (var resident in city.residents) {
				if (resident.isResisting) {
					if (resident.nationality != city.owner.civilization)
						continue;
					resident.isResisting = false;
				} else if (resident.IsLaborer || city.owner.HasTech(resident.citizenType.PrerequisiteTech)) {
					continue;
				}
				// Specialists whose technology is missing cannot supply free
				// police, construction or research to the new ruler.
				resident.citizenType = game.citizenTypes.First(t => t.IsDefaultCitizen);
				CityTileAssignmentAI.AssignNewCitizenToTile(game, resident);
			}
		}

		public static void StartResisting(CityResident resident) {
			if (resident.tileWorked != Tile.NONE) {
				resident.tileWorked.personWorkingTile = null;
				resident.tileWorked = Tile.NONE;
			}
			resident.citizenType = EngineStorage.gameData.citizenTypes.Find(x => x.IsDefaultCitizen);
			resident.isResisting = true;
		}

		// The units that keep order as military police: the owner's ground units
		// that can attack. The units inside an army count, the army itself doesn't.
		private static bool CanPolice(MapUnit unit) => unit.IsLandUnit() && !unit.IsArmy() && unit.unitType.attack >= 1
			&& (!unit.IsLoaded() || (unit.Carrier() is MapUnit army && army.IsArmy() && !army.IsLoaded()));

		public static int PoliceUnits(City city) =>
			city.location.unitsOnTile.Count(u => u.owner == city.owner && CanPolice(u));

		// An army travels as a single order, including all its members.
		internal static int PoliceStrength(MapUnit unit) =>
			unit.IsArmy() ? unit.ArmyMembers().Count(CanPolice) : CanPolice(unit) ? 1 : 0;

		// The units that can quell resisters are those that hold a city against
		// a culture flip: able to attack or defend, with an army counted beside
		// its members.
		public static int QuellingUnits(City city) => CultureFlip.Garrison(city);

		internal static int QuellingStrength(MapUnit unit) =>
			(CultureFlip.StandsGuard(unit) ? 1 : 0) + (unit.IsArmy() ? unit.ArmyMembers().Count(CultureFlip.StandsGuard) : 0);

		// How many resisters each unit takes on in a turn.
		internal static int ResidentsPerUnit(Player ruler, GameData gameData) =>
			Math.Max(0, ruler.PersonalDifficulty(gameData).MilitaryLaw);

		// Each turn for each of the player's cities: quell resisters, then
		// assimilate foreigners.
		public static void DoTurn(Player player, GameData gameData) {
			foreach (City city in player.cities.ToList()) {
				QuellResisters(city, gameData);
				Assimilate(city);
			}
		}

		public static void QuellResisters(City city, GameData gameData) {
			if (city.ResisterCount() == 0) {
				return;
			}
			// Each attempt takes on the first citizen still resisting, and is
			// spent even if it fails (Civ3Conquests.exe 0x4b2ea0).
			int quelled = 0;
			for (int attempts = QuellingUnits(city) * ResidentsPerUnit(city.owner, gameData); attempts > 0; --attempts) {
				CityResident resident = city.residents.Find(r => r.isResisting);
				if (resident == null) {
					break;
				}
				Player home = HomeOf(resident, gameData);
				bool keepsResisting = home != null && home != city.owner && PlayerRelationship.AtWar(city.owner, home)
					&& GameData.rng.NextDouble() * 100 < ContinuedChance(city.owner, home);
				if (keepsResisting) {
					continue;
				}
				resident.isResisting = false;
				++quelled;
				CityTileAssignmentAI.AssignNewCitizenToTile(gameData, resident);
			}
			if (quelled > 0) {
				gameData.cityEconomyTrace?.Invoke(city, GameData.CityEvent.Quelled);
				if (city.owner.isHuman && city.ResisterCount() == 0)
					new MsgShowTemporaryPopup(city.owner.id, Translation.TrFormat("Resistance has ended in {0}.", city.name), city.location).send();
				log.Information($"{city.name}: {quelled} resisters quelled, {city.ResisterCount()} left");
			}
		}

		public static void Assimilate(City city) {
			int chance = city.owner.government?.assimilationChance ?? 0;
			if (chance <= 0) {
				return;
			}
			foreach (CityResident resident in city.residents) {
				if (resident.isResisting || resident.nationality == null || resident.nationality == city.owner.civilization) {
					continue;
				}
				if (GameData.rng.NextDouble() * 100 < chance) {
					resident.nationality = city.owner.civilization;
				}
			}
		}
	}
}
