using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData.Save;
using Serilog;

namespace C7GameData;

// Civ3's diplomatic and espionage missions, per the manual (chapter 12) and
// Oystein's "A Study of Espionage Missions" (CivFanatics), with the values
// from the BIQ:
//
// - Diplomatic missions (investigate a city, steal a technology) are run by
//   an embassy, which works only in peace, or by a planted spy, which goes
//   on working in war.
// - With the Intelligence Agency built, an embassy can try to plant a spy
//   in the rival's capital: half the time (60% for a civilization with
//   veteran spies). A failed attempt marks the rival, and until the mark
//   clears (a 1 in 3 chance each turn) every new attempt fails too.
// - A planted spy, with the Intelligence Agency, also steals the world map
//   or the military plans (showing where the rival's units are for the
//   rest of the turn), sabotages production (half the shields stored in a
//   city), spreads propaganda, or exposes a rival's spy planted with us.
// - A mission costs distance * level + base * a factor of the mission: the
//   distance from the target city (or the capital) to our nearest city, the
//   level of that city (1 town, 2 city, 3 metropolis). Missions with a
//   choice of risk cost 3/2 when done carefully and double when done
//   safely, and are more likely to get away: 40/55/65% for an embassy,
//   60/75/85% for a spy and 70/85/95% for a veteran spy, then succeed 4
//   times in 5.
// - Propaganda sways each citizen with a chance in percent of: 10 for
//   veteran spies, the bribery modifier of our government against theirs,
//   what their opinion of our culture is worth, -5 for each unit in the
//   city, -20 for a courthouse, -40 for the capital and +20 for a citizen of
//   our nationality, halved in a city celebrating We Love the King Day
//   ("significantly increases the chance of failure", the manual). The
//   city joins us when at least 3 in 4 citizens are
//   swayed. Cities of a Democracy are immune; propaganda is never caught.
//   When the city holds, the swayed citizens are confused: "Each will give
//   1 unhappy face", one fewer each turn, and new propaganda raises their
//   number to the newly swayed rather than adding to it (Oystein, same
//   study).
// - A mission that is caught is an international incident: the planted spy
//   is lost, and the rival "is likely to treat your treachery as an act of
//   war" (the manual), unless the two are good friends.
//
// What the rival does about an incident and when the AI spies are our own
// model, as are the veteran spies' +10 to propaganda (the sources disagree
// on its sign) and the halving for a celebration.
public static class Espionage {
	private static ILogger log = Log.ForContext(typeof(Espionage));

	public enum Mission {
		InvestigateCity,
		StealTech,
		StealWorldMap,
		PlantSpy,
		StealPlans,
		Propaganda,
		Sabotage,
		ExposeSpy,
	}

	public enum Risk { Immediate, Carefully, Safely }

	public enum Agent { Embassy, Spy, VeteranSpy }

	public class Result {
		public Mission mission;
		public bool succeeded;
		// Whether the rival caught the agent: an international incident.
		public bool caught;
		// Whether the rival declared war over it.
		public bool war;
		public int cost;
		public City city;
		public Tech stolenTech;
		public int shieldsDestroyed;
		public int citizensSwayed;
		public bool cityJoined;
		// Expose spy found no spy to expose.
		public bool noSpyFound;
	}

	public static readonly Mission[] Missions = (Mission[])Enum.GetValues(typeof(Mission));

	public static bool IsDiplomatic(Mission m) => m is Mission.InvestigateCity or Mission.StealTech;

	public static bool NeedsCity(Mission m) => m is Mission.InvestigateCity or Mission.Propaganda or Mission.Sabotage;

	public static bool HasRisk(Mission m) => m is Mission.StealTech or Mission.StealWorldMap or Mission.StealPlans or Mission.Sabotage or Mission.ExposeSpy;

	public const int TurnsBetweenAIMissions = 10;

	private static int BaseCost(Mission m) => m switch {
		Mission.InvestigateCity => 10,
		Mission.StealTech => 10,
		Mission.StealWorldMap => 1,
		Mission.PlantSpy => 60,
		Mission.StealPlans => 10,
		Mission.Propaganda => 100,
		Mission.Sabotage => 10,
		Mission.ExposeSpy => 80,
		_ => 0,
	};

	public static bool HasSpy(Player owner, Player host) {
		return PlayerRelationship.TryGetRelationship(owner, host, out PlayerRelationship r) && r.hasSpy;
	}

	public static bool HasIntelligenceAgency(Player p) {
		return p.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsSpyMissions));
	}

	// An embassy is shut while at war.
	private static bool EmbassyOpen(Player actor, Player target) {
		return Treaties.HasEmbassy(actor, target) && PlayerRelationship.AtPeace(actor, target);
	}

	public static Agent AgentOf(Player actor, Player target) {
		if (!HasSpy(actor, target)) {
			return Agent.Embassy;
		}
		return actor.government is { veteranSpies: true } ? Agent.VeteranSpy : Agent.Spy;
	}

	private static City CapitalOf(Player p) {
		return p.cities.Find(c => c.IsCapital()) ?? p.cities.FirstOrDefault();
	}

	// The techs the target knows that the actor could research next.
	public static List<Tech> StealableTechs(GameData gameData, Player actor, Player target) {
		return actor.GetAvailableTechsToResearch(gameData.techs)
			.Where(t => target.knownTechs.Contains(t.id))
			.ToList();
	}

	// Whether the actor can launch the mission against the target at all,
	// leaving aside the city and the gold.
	public static bool IsAvailable(GameData gameData, Player actor, Player target, Mission mission) {
		if (actor == target || actor.isBarbarians || target.isBarbarians || actor.defeated || target.defeated
			|| !actor.isIncludedInGame || !target.isIncludedInGame || !Enum.IsDefined(mission)
			|| !actor.playerRelationships.ContainsKey(target.id) || target.cities.Count == 0 || actor.cities.Count == 0) {
			return false;
		}
		if (IsDiplomatic(mission)) {
			if (!EmbassyOpen(actor, target) && !HasSpy(actor, target)) {
				return false;
			}
			return mission != Mission.StealTech || StealableTechs(gameData, actor, target).Count > 0;
		}
		if (!HasIntelligenceAgency(actor)) {
			return false;
		}
		if (mission == Mission.PlantSpy) {
			return EmbassyOpen(actor, target) && !HasSpy(actor, target);
		}
		if (!HasSpy(actor, target)) {
			return false;
		}
		return mission != Mission.Propaganda || target.government is not { immuneToPropaganda: true };
	}

	// The cities a mission can be aimed at: any of the target's for the
	// missions that need a city, else its capital.
	public static List<City> TargetCities(Player target, Mission mission) {
		if (NeedsCity(mission)) {
			return target.cities.ToList();
		}
		City capital = CapitalOf(target);
		return capital == null ? new() : new() { capital };
	}

	public static int? Cost(GameData gameData, Player actor, Player target, Mission mission, City city, Risk risk) {
		City at = NeedsCity(mission) ? city : CapitalOf(target);
		if (at == null || at.owner != target || !target.cities.Contains(at) || at.location.cityAtTile != at
				|| actor.cities.Count == 0 || !Enum.IsDefined(mission) || !Enum.IsDefined(risk)) {
			return null;
		}
		int distance = actor.cities.Min(c => c.location.DistanceTo(at.location));
		double factor = mission switch {
			Mission.InvestigateCity => at.residents.Count,
			Mission.StealTech => (double)target.knownTechs.Count * TechRate(gameData) / 100.0,
			Mission.StealWorldMap => (gameData.map.numTilesWide + gameData.map.numTilesTall) / 2.0,
			Mission.StealPlans => target.units.Count,
			Mission.Propaganda => at.residents.Count * (1 + (double)CultureFlip.TotalCulture(target) / Math.Max(1, CultureFlip.TotalCulture(actor))),
			Mission.Sabotage => at.shieldsStored,
			_ => 1,
		};
		// Keep the two integer rounding steps, even for large scenario values.
		double basePrice = (double)distance * at.SizeLevel() + Math.Truncate(BaseCost(mission) * factor);
		if (factor < 0 || basePrice is < 0 or > int.MaxValue)
			return null;
		long cost = (long)basePrice;
		if (HasRisk(mission)) {
			cost = risk switch {
				Risk.Carefully => cost * 3 / 2,
				Risk.Safely => cost * 2,
				_ => cost,
			};
		}
		return cost <= int.MaxValue ? (int)cost : null;
	}

	private static int TechRate(GameData gameData) => gameData.map.techRate > 0 ? gameData.map.techRate : 100;

	// The chance, in percent, that the agent gets away undiscovered.
	public static int GetawayChance(Player actor, Player target, Mission mission, Risk risk) {
		if (!HasRisk(mission)) {
			return 100;
		}
		int[] chances = AgentOf(actor, target) switch {
			Agent.VeteranSpy => new[] { 70, 85, 95 },
			Agent.Spy => new[] { 60, 75, 85 },
			_ => new[] { 40, 55, 65 },
		};
		return chances[(int)risk];
	}

	// The chance, in percent, that the mission succeeds, as far as the actor
	// knows it: a mark from a failed attempt to plant a spy is secret, and
	// propaganda depends on every citizen (see PropagandaChance).
	public static int SuccessChance(Player actor, Player target, Mission mission, Risk risk) {
		return mission switch {
			Mission.InvestigateCity => 100,
			Mission.PlantSpy => actor.government is { veteranSpies: true } ? 60 : 50,
			Mission.Propaganda => 100,
			_ => GetawayChance(actor, target, mission, risk) * 4 / 5,
		};
	}

	// The chance, in percent, that propaganda sways the citizen.
	public static int PropagandaChance(GameData gameData, Player actor, City city, CityResident citizen) {
		Player target = city.owner;
		int chance = actor.government is { veteranSpies: true } ? 10 : 0;
		if (actor.government != null && target.government != null) {
			chance += actor.government.briberyModifiers.GetValueOrDefault(target.government.name, 0);
		}
		chance += Resistance.Opinion(gameData.rules, CultureFlip.TotalCulture(target), CultureFlip.TotalCulture(actor)).propagandaChance;
		chance -= 5 * city.location.unitsOnTile.Count;
		if (city.ActiveBuildings().Any(b => b.resistantToPropaganda)) {
			chance -= 20;
		}
		if (city.IsCapital()) {
			chance -= 40;
		}
		if (citizen.nationality == actor.civilization) {
			chance += 20;
		}
		if (city.celebratingWeLoveTheKingDay && chance > 0) {
			chance /= 2;
		}
		return Math.Clamp(chance, 0, 100);
	}

	public static bool CanAfford(GameData gameData, Player actor, Player target, Mission mission, City city, Risk risk) {
		int? cost = Cost(gameData, actor, target, mission, city, risk);
		return cost.HasValue && actor.gold >= cost.Value;
	}

	// Launches the mission and pays for it. Returns null if it can't be
	// launched.
	public static Result Execute(GameData gameData, Player actor, Player target, Mission mission, City city, Risk risk, Random random = null) {
		random ??= GameData.rng;
		if (!HasRisk(mission)) {
			risk = Risk.Immediate;
		}
		if (!NeedsCity(mission)) {
			city = CapitalOf(target);
		}
		if (!IsAvailable(gameData, actor, target, mission)
				|| Cost(gameData, actor, target, mission, city, risk) is not int cost || actor.gold < cost) {
			return null;
		}

		Result result = new() { mission = mission, city = city, cost = cost };
		actor.gold -= result.cost;
		PlayerRelationship ours = actor.playerRelationships[target.id];

		if (mission == Mission.PlantSpy) {
			result.succeeded = !ours.plantSpyFailed && random.Next(100) < SuccessChance(actor, target, mission, risk);
			if (result.succeeded) {
				ours.hasSpy = true;
			} else {
				ours.plantSpyFailed = true;
				result.caught = true;
			}
		} else if (HasRisk(mission)) {
			result.caught = random.Next(100) >= GetawayChance(actor, target, mission, risk);
			result.succeeded = !result.caught && random.Next(100) < 80;
		} else {
			result.succeeded = true;
		}

		if (result.succeeded) {
			Accomplish(gameData, actor, target, result, random);
		}
		if (result.caught) {
			if (mission != Mission.PlantSpy) {
				ours.hasSpy = false;
			}
			result.war = OnIncident(gameData, actor, target, mission);
		}
		log.Information($"{actor} ran {mission} against {target} for {result.cost} gold: "
			+ $"{(result.succeeded ? "success" : "failure")}{(result.caught ? ", caught" : "")}");
		return result;
	}

	private static void Accomplish(GameData gameData, Player actor, Player target, Result result, Random random) {
		switch (result.mission) {
			case Mission.StealTech:
				List<Tech> techs = StealableTechs(gameData, actor, target);
				result.stolenTech = techs[random.Next(techs.Count)];
				actor.AcquireTechs(gameData, new[] { result.stolenTech });
				break;
			case Mission.StealWorldMap:
				actor.tileKnowledge.LearnTilesFrom(target.tileKnowledge, target.tileKnowledge.knownTiles.ToList());
				break;
			case Mission.StealPlans:
				actor.playerRelationships[target.id].plansStolenTurn = gameData.turn;
				break;
			case Mission.Sabotage:
				result.shieldsDestroyed = result.city.shieldsStored / 2;
				result.city.SetStoredShields(result.city.shieldsStored - result.shieldsDestroyed);
				break;
			case Mission.Propaganda:
				City city = result.city;
				result.citizensSwayed = city.residents.Count(c => random.Next(100) < PropagandaChance(gameData, actor, city, c));
				result.cityJoined = result.citizensSwayed * 4 >= city.residents.Count * 3;
				result.succeeded = result.cityJoined;
				if (result.cityJoined) {
					city.confusedCitizens = 0;
					CityInteractions.FlipCity(city, actor);
				} else {
					city.confusedCitizens = Math.Max(city.confusedCitizens, result.citizensSwayed);
				}
				break;
			case Mission.ExposeSpy:
				if (PlayerRelationship.TryGetRelationship(target, actor, out PlayerRelationship theirs) && theirs.hasSpy) {
					theirs.hasSpy = false;
				} else {
					result.noSpyFound = true;
					result.succeeded = false;
				}
				break;
		}
	}

	// The target caught the actor's agent. It holds it against the actor; an
	// AI at peace goes to war over it unless it is friendly. A human target
	// hears of it and decides for itself. Returns whether war was declared.
	public static bool OnIncident(GameData gameData, Player actor, Player target, Mission mission) {
		if (PlayerRelationship.TryGetRelationship(target, actor, out PlayerRelationship theirs)) {
			theirs.attitudeMemory += 2;
		}
		if (target.isHuman) {
			new MsgEspionageIncident(actor, target, mission).send();
			return false;
		}
		if (PlayerRelationship.AtWar(target, actor)) {
			return false;
		}
		Attitude.Band band = Attitude.Of(target, actor, gameData);
		if (band is Attitude.Band.Polite or Attitude.Band.Gracious) {
			return false;
		}
		log.Information($"{target} caught {actor}'s agents and declares war");
		target.DeclareWarOn(actor, gameData.turn, provoked: true);
		new MsgWarDeclarationNotification(target, actor).send();
		return true;
	}

	// Whether the viewer has stolen the owner's military plans this turn and
	// so sees where its units are.
	public static bool SeesUnitsOf(GameData gameData, Player viewer, Player owner) {
		return viewer != owner
			&& PlayerRelationship.TryGetRelationship(viewer, owner, out PlayerRelationship r)
			&& r.plansStolenTurn == gameData.turn;
	}

	// The mark of a failed attempt to plant a spy clears with a 1 in 3
	// chance each turn.
	public static void DoTurn(GameData gameData, Random random = null) {
		random ??= GameData.rng;
		foreach (Player player in gameData.players) {
			foreach (PlayerRelationship r in player.playerRelationships.Values) {
				if (r.plantSpyFailed && random.Next(3) == 0) {
					r.plantSpyFailed = false;
				}
			}
		}
		foreach (City city in gameData.cities.Where(c => c.confusedCitizens > 0)) {
			city.confusedCitizens--;
		}
	}
}
