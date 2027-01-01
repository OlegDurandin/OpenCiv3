using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData.Save;
using Serilog;

namespace C7GameData;

// Civ3's diplomatic and espionage missions, as Conquests 1.22 runs them (the
// addresses are those of Civ3Conquests.exe):
//
// - A mission is run by our embassy, which needs peace, or by our spy, which
//   also works in war and needs the Intelligence Agency (0x504460, 0x5a5cd0).
//   The BIQ says which of the two can run each mission and what it costs at
//   least (Rules.EspionageMissions). Neither works during anarchy, nor
//   against a government immune to the mission.
// - The price (0x523ee0) is a base that depends on the mission, plus the
//   distance from the target city (or the capital) to our nearest city times
//   the level of that city, less a discount for our nationals living there.
//   Where there is a choice of risk, working carefully costs 3/2 of that and
//   safely double (0x524180).
// - An agent does its work with a chance of 60% for an embassy and 75% for a
//   spy, -20 when rushed and +10 when safe, 95 at most; then the experience
//   our government gives its agents changes it (0x5244b0). Spies are planted
//   with a chance of 50% before experience.
// - Stealing a technology or the map: an agent who fails is caught; one who
//   gets through still comes back empty-handed 1 time in 5 (0x526e40,
//   0x527510). Stealing plans, sabotage and exposing a spy: an agent who
//   fails is caught, and one who succeeds is found out afterwards 10%, 20%
//   and 10% of the time (0x527c50, 0x528480, 0x5288a0).
// - A failed attempt to plant a spy marks the rival, and until the mark
//   clears (a 1 in 3 chance each turn) every new attempt fails too.
// - Propaganda (0x528060) sways each citizen on its own, see
//   PropagandaChance. The city joins us when at least 3 in 4 are swayed;
//   otherwise the swayed are confused and unhappy, one fewer each turn. It is
//   never caught.
// - A mission that is caught is an international incident (0x502d60): the
//   rival remembers it, a spy is lost, and an AI weighs going to war as it
//   does over a refused ultimatum (see Tribute.Escalates).
//
// Ours: a technology to steal is picked before the mission, where Civ3 asks
// afterwards, and the theft can't be tried when there is nothing we could
// learn.
public static class Espionage {
	private static ILogger log = Log.ForContext(typeof(Espionage));

	// In the order of Rules.EspionageMissions, after the embassy.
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

	public enum Agent { Embassy, Spy }

	public class Result {
		public Mission mission;
		public Agent agent;
		public bool succeeded;
		// Whether the rival caught the agent: an international incident. It
		// may happen after a success.
		public bool caught;
		// Whether the rival declared war over it.
		public bool war;
		public int cost;
		public City city;
		public Tech stolenTech;
		public int shieldsDestroyed;
		public int citizensSwayed;
		public bool cityJoined;
	}

	public static readonly Mission[] Missions = (Mission[])Enum.GetValues(typeof(Mission));

	private static readonly int[] RiskPrice = [100, 150, 200];
	private static readonly int[] RiskChance = [-20, 0, 10];
	private static readonly int[] ExperienceChance = [-30, 0, 10, 25];

	public static int RuleIndex(Mission m) => (int)m + 1;

	private static EspionageMissionRule RuleOf(Player p, int index) {
		List<EspionageMissionRule> rules = p.rules?.EspionageMissions;
		return rules != null && index < rules.Count ? rules[index] : new Rules().EspionageMissions[index];
	}

	public static bool NeedsCity(Mission m) => m is Mission.InvestigateCity or Mission.Propaganda or Mission.Sabotage;

	public static bool HasRisk(Mission m) => m is Mission.StealTech or Mission.StealWorldMap or Mission.StealPlans or Mission.Sabotage or Mission.ExposeSpy;

	public static bool HasSpy(Player owner, Player host) {
		return PlayerRelationship.TryGetRelationship(owner, host, out PlayerRelationship r) && r.hasSpy;
	}

	public static bool HasIntelligenceAgency(Player p) {
		return p.OwnsBuilding(b => b.HasWonderFlag(SaveBuilding.WonderFlag.AllowsSpyMissions));
	}

	public static bool InAnarchy(Player p) => p.government is { transitionType: true };

	// Whether the player has such agents to send at all.
	public static bool CanSend(GameData gameData, Player actor, Agent agent) {
		if (InAnarchy(actor)) {
			return false;
		}
		return agent == Agent.Spy
			? HasIntelligenceAgency(actor)
			: actor.cities.Any(c => c.IsCapital()) && Treaties.KnowsTechWith(actor, gameData, t => t.EnablesDiplomats);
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

	public static bool IsImmune(Player target, Mission mission) => target.government?.immuneToMission == RuleIndex(mission);

	// Whether the actor can launch the mission against the target at all,
	// leaving aside the city and the gold.
	public static bool IsAvailable(GameData gameData, Player actor, Player target, Mission mission) {
		return Agents(gameData, actor, target, mission).Count > 0;
	}

	// The agents that can run the mission against the target now.
	public static List<Agent> Agents(GameData gameData, Player actor, Player target, Mission mission) {
		return new[] { Agent.Embassy, Agent.Spy }.Where(a => IsAvailable(gameData, actor, target, mission, a)).ToList();
	}

	public static bool IsAvailable(GameData gameData, Player actor, Player target, Mission mission, Agent agent) {
		if (actor == target || actor.isBarbarians || target.isBarbarians || actor.defeated || target.defeated
			|| !actor.isIncludedInGame || !target.isIncludedInGame || !Enum.IsDefined(mission) || !Enum.IsDefined(agent)
			|| !actor.playerRelationships.ContainsKey(target.id) || target.cities.Count == 0 || actor.cities.Count == 0) {
			return false;
		}
		EspionageMissionRule rule = RuleOf(actor, RuleIndex(mission));
		if (!(agent == Agent.Spy ? rule.bySpy : rule.byDiplomat) || !CanSend(gameData, actor, agent) || IsImmune(target, mission)) {
			return false;
		}
		// An embassy is shut while at war.
		if (agent == Agent.Embassy && !(Treaties.HasEmbassy(actor, target) && PlayerRelationship.AtPeace(actor, target))) {
			return false;
		}
		if (mission == Mission.PlantSpy) {
			return !HasSpy(actor, target) && target.cities.Any(c => c.IsCapital());
		}
		if (agent == Agent.Spy && !HasSpy(actor, target)) {
			return false;
		}
		return mission != Mission.StealTech || StealableTechs(gameData, actor, target).Count > 0;
	}

	// The cities the actor can aim a mission at: those of the target it knows
	// of for the missions that need a city, else its capital.
	public static List<City> TargetCities(Player actor, Player target, Mission mission) {
		if (NeedsCity(mission)) {
			return target.cities.Where(c => actor.tileKnowledge.isTileKnown(c.location)).ToList();
		}
		City capital = CapitalOf(target);
		return capital == null ? new() : new() { capital };
	}

	public static int? Cost(GameData gameData, Player actor, Player target, Mission mission, City city, Risk risk) {
		if (!Enum.IsDefined(mission) || !Enum.IsDefined(risk)) {
			return null;
		}
		City at = NeedsCity(mission) ? city : CapitalOf(target);
		if (at == null || at.owner != target || !target.cities.Contains(at) || at.location.cityAtTile != at) {
			return null;
		}
		long unit = RuleOf(actor, RuleIndex(mission)).baseCost;
		int size = at.residents.Count;
		long price = mission switch {
			Mission.InvestigateCity => unit * size,
			Mission.StealTech => unit * target.knownTechs.Count * TechRate(gameData) / 100,
			Mission.StealWorldMap => unit * (gameData.map.numTilesWide + gameData.map.numTilesTall) / 2,
			Mission.StealPlans => unit * target.units.Count,
			Mission.Propaganda => PropagandaPrice(unit * size, actor, target),
			Mission.Sabotage => unit * at.shieldsStored,
			_ => unit,
		};
		if (price < 0 || WithTravel(price, actor, at) is not long total) {
			return null;
		}
		if (HasRisk(mission)) {
			total = total * RiskPrice[(int)risk] / 100;
		}
		return total is >= 0 and <= int.MaxValue ? (int)total : null;
	}

	// What an embassy costs, or null if the host has no city or we have none.
	public static int? EmbassyCost(Player actor, Player host) {
		City capital = CapitalOf(host);
		if (capital == null) {
			return null;
		}
		return WithTravel(RuleOf(actor, 0).baseCost + capital.residents.Count, actor, capital) is long price and >= 0 and <= int.MaxValue
			? (int)price : null;
	}

	// A rich and cultured target is harder to sway than a poor one: half the
	// price again for each time its treasury holds ours, and all of it for
	// each time its culture holds ours.
	private static long PropagandaPrice(long unit, Player actor, Player target) {
		return unit + unit / 2 * Math.Max(0, target.gold) / Math.Max(1, actor.gold)
			+ unit * CultureFlip.TotalCulture(target) / Math.Max(1, CultureFlip.TotalCulture(actor));
	}

	// The price with the way there, and the help of our nationals in the city.
	private static long? WithTravel(long price, Player actor, City at) {
		if (actor.cities.Count == 0) {
			return null;
		}
		price += (long)actor.cities.Min(c => c.location.DistanceTo(at.location)) * at.SizeLevel();
		int size = at.residents.Count;
		int friends = at.residents.Count(r => r.nationality == actor.civilization);
		return price * (2 * size - friends + 1) / (2 * size + 1);
	}

	private static int TechRate(GameData gameData) => gameData.map.techRate > 0 ? gameData.map.techRate : 100;

	private static int WithExperience(int chance, Player actor, Agent agent) {
		int level = actor.government == null ? 1 : agent == Agent.Spy ? actor.government.spyLevel : actor.government.diplomatLevel;
		return Math.Clamp(chance + ExperienceChance[Math.Clamp(level, 0, 3)], 0, 100);
	}

	// The chance, in percent, that the agent does its work. Propaganda depends
	// on every citizen instead, see PropagandaChance.
	private static int WorkChance(Player actor, Mission mission, Risk risk, Agent agent) {
		int chance = mission switch {
			Mission.PlantSpy => 50,
			_ when HasRisk(mission) => Math.Clamp((agent == Agent.Spy ? 75 : 60) + RiskChance[(int)risk], 0, 95),
			_ => 100,
		};
		return mission == Mission.Propaganda ? 100 : WithExperience(chance, actor, agent);
	}

	// How often, in percent, an agent that did its work brings back something.
	private static int LootChance(Mission mission) => mission is Mission.StealTech or Mission.StealWorldMap ? 80 : 100;

	// How often, in percent, an agent that did its work is found out later.
	private static int ExposureChance(Mission mission) => mission switch {
		Mission.StealPlans or Mission.ExposeSpy => 10,
		Mission.Sabotage => 20,
		_ => 0,
	};

	// The chance, in percent, that the mission succeeds, as far as the actor
	// knows it: a mark from a failed attempt to plant a spy is secret, and so
	// is whether there is a spy to expose.
	public static int SuccessChance(Player actor, Mission mission, Risk risk, Agent agent) {
		return WorkChance(actor, mission, risk, agent) * LootChance(mission) / 100;
	}

	// The chance, in percent, that the agent isn't caught.
	public static int GetawayChance(Player actor, Mission mission, Risk risk, Agent agent) {
		return mission == Mission.InvestigateCity ? 100
			: WorkChance(actor, mission, risk, agent) * (100 - ExposureChance(mission)) / 100;
	}

	// The chance, in percent, that propaganda sways the citizen.
	public static int PropagandaChance(GameData gameData, Player actor, City city, CityResident citizen, Agent agent = Agent.Spy) {
		Player target = city.owner;
		int chance = WithExperience(Resistance.Opinion(gameData.rules, CultureFlip.TotalCulture(target),
			CultureFlip.TotalCulture(actor)).propagandaChance, actor, agent);
		if (actor.government != null && target.government != null) {
			chance += actor.government.briberyModifiers.GetValueOrDefault(target.government.name, 0);
		}
		chance -= 5 * city.location.unitsOnTile.Count;
		if (city.ActiveBuildings().Any(b => b.resistantToPropaganda)) {
			chance -= 20;
		}
		if (city.IsCapital()) {
			chance -= 40;
		}
		if (city.celebratingWeLoveTheKingDay) {
			chance -= 10;
		}
		if (city.isInCivilDisorder) {
			chance += 10;
		}
		if (citizen.nationality == actor.civilization) {
			chance += 20;
		}
		return Math.Clamp(chance, 0, 95);
	}

	// Launches the mission and pays for it. Returns null if it can't be
	// launched. The embassy goes first if no agent is named. A technology to
	// steal can be named, else the most valuable one is taken.
	public static Result Execute(GameData gameData, Player actor, Player target, Mission mission, City city, Risk risk,
			Random random = null, Agent? agent = null, Tech tech = null) {
		random ??= GameData.rng;
		if (!HasRisk(mission)) {
			risk = Risk.Immediate;
		}
		if (!NeedsCity(mission)) {
			city = CapitalOf(target);
		}
		List<Agent> agents = Agents(gameData, actor, target, mission);
		if (agents.Count == 0 || (agent is Agent wanted && !agents.Contains(wanted))
				|| Cost(gameData, actor, target, mission, city, risk) is not int cost || actor.gold < cost) {
			return null;
		}

		Result result = new() { mission = mission, agent = agent ?? agents[0], city = city, cost = cost };
		actor.gold -= result.cost;
		PlayerRelationship ours = actor.playerRelationships[target.id];

		bool Roll(int chance) => random.Next(100) < chance;
		bool worked = mission == Mission.Propaganda || Roll(WorkChance(actor, mission, risk, result.agent));
		if (mission == Mission.PlantSpy && ours.plantSpyFailed) {
			worked = false;
		} else if (mission == Mission.ExposeSpy && !HasSpy(target, actor)) {
			worked = false;
		}
		result.succeeded = worked && (LootChance(mission) == 100 || Roll(LootChance(mission)));
		if (mission is not (Mission.InvestigateCity or Mission.Propaganda)) {
			result.caught = !worked || (ExposureChance(mission) > 0 && Roll(ExposureChance(mission)));
		}

		if (result.succeeded) {
			Accomplish(gameData, actor, target, result, random, tech);
		} else if (mission == Mission.PlantSpy) {
			ours.plantSpyFailed = true;
		}
		if (result.caught) {
			if (result.agent == Agent.Spy) {
				ours.hasSpy = false;
			}
			result.war = OnIncident(gameData, actor, target, mission);
		}
		log.Information($"{actor} ran {mission} against {target} for {result.cost} gold: "
			+ $"{(result.succeeded ? "success" : "failure")}{(result.caught ? ", caught" : "")}");
		return result;
	}

	private static void Accomplish(GameData gameData, Player actor, Player target, Result result, Random random, Tech tech) {
		switch (result.mission) {
			case Mission.InvestigateCity:
				// Our agents also see the country around it.
				actor.tileKnowledge.LearnTilesFrom(target.tileKnowledge, result.city.location.GetTilesWithinRankDistance(2));
				break;
			case Mission.PlantSpy:
				actor.playerRelationships[target.id].hasSpy = true;
				break;
			case Mission.StealTech:
				List<Tech> techs = StealableTechs(gameData, actor, target);
				result.stolenTech = techs.Contains(tech) ? tech
					: techs.OrderByDescending(t => Trade.TechnologyValue(gameData, t, actor)).First();
				actor.AcquireTechs(gameData, new[] { result.stolenTech });
				break;
			case Mission.StealWorldMap:
				actor.tileKnowledge.LearnTilesFrom(target.tileKnowledge, target.tileKnowledge.knownTiles.ToList());
				break;
			case Mission.StealPlans:
				actor.playerRelationships[target.id].plansStolenTurn = gameData.turn;
				break;
			case Mission.Sabotage:
				// The city keeps half, rounded down.
				int left = result.city.shieldsStored / 2;
				result.shieldsDestroyed = result.city.shieldsStored - left;
				result.city.SetStoredShields(left);
				break;
			case Mission.Propaganda:
				City city = result.city;
				result.citizensSwayed = city.residents.Count(c => random.Next(100) < PropagandaChance(gameData, actor, city, c, result.agent));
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
				target.playerRelationships[actor.id].hasSpy = false;
				break;
		}
	}

	// The target caught the actor's agent and holds it against the actor. An
	// AI at peace may go to war over it. A human target hears of it and
	// decides for itself. Returns whether war was declared.
	public static bool OnIncident(GameData gameData, Player actor, Player target, Mission mission) {
		if (PlayerRelationship.TryGetRelationship(target, actor, out PlayerRelationship theirs)) {
			theirs.attitudeMemory += 4;
			theirs.spiesCaught++;
		}
		if (target.isHuman) {
			new MsgEspionageIncident(actor, target, mission).send();
			return false;
		}
		if (PlayerRelationship.AtWar(target, actor) || !Tribute.Escalates(gameData, target, actor)) {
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
