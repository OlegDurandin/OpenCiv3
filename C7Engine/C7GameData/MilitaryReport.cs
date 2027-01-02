using System;
using System.Collections.Generic;
using System.Linq;

namespace C7GameData;

// What the Military Advisor knows and advises, read from Civ3Conquests.exe
// (the lists 0x572100 and 0x572900, the prisoners 0x574f70, the advice
// 0x4299f0).
public static class MilitaryReport {
	public enum Balance { Weak, Average, Strong }

	public enum Topic { Balance, Support, Barbarians, Spies }

	public enum Counsel { Weak, Average, Strong, TooCostly, MoreUnits, Camp, SendSpies }

	// The unit, tribe and city are there when the counsel names them.
	public record Advice(Counsel Counsel, UnitPrototype Unit = null, int? Tribe = null, City City = null);

	public record Force(UnitPrototype Type, List<MapUnit> Units);

	// War shows us their units; only a spy shows us their towns.
	public static bool SeesUnits(Player viewer, Player owner) =>
		SeesCities(viewer, owner) || PlayerRelationship.AtWar(viewer, owner);

	public static bool SeesCities(Player viewer, Player owner) =>
		viewer == owner || Espionage.HasSpy(viewer, owner);

	// Leaders and captives are reported apart. Privateers give nothing away.
	public static List<Force> Forces(Player viewer, Player owner) {
		if (!SeesUnits(viewer, owner)) return [];
		return owner.units.Where(u => !u.unitType.isLeader && !u.IsCaptive() && u.NationalityVisibleTo(viewer))
			.GroupBy(u => u.unitType)
			.Select(group => new Force(group.Key, group.ToList()))
			.ToList();
	}

	public static List<MapUnit> Garrison(Player viewer, City city) =>
		city.location.unitsOnTile.Where(u => u.owner == city.owner && !u.unitType.isLeader && u.NationalityVisibleTo(viewer)).ToList();

	public static List<MapUnit> Leaders(Player player) => player.units.Where(u => u.unitType.isLeader).ToList();

	public static List<MapUnit> Captured(Player player) => player.units.Where(u => u.IsCaptive()).ToList();

	public static List<MapUnit> Lost(Player player, GameData gameData) =>
		gameData.players.Where(p => p != player).SelectMany(Captured)
			.Where(u => string.Equals(u.nationality.name, player.civilization.name, StringComparison.CurrentCultureIgnoreCase)).ToList();

	// The advisor sets aside the units that cost nothing in the first place.
	public static (int total, int allowed, int cost) Support(Player player) {
		var (total, allowed, cost) = player.TotalUnitsAllowedUnitsAndSupportCost();
		int free = player.units.Count(u => !u.RequiresSupport());
		return (total - free, allowed - free, cost);
	}

	// Hit points left count here, and so does being fortified: unlike
	// Player.CalculateMilitaryStrength, which the AIs reckon with. An army is
	// worth the average of its members, who count for themselves as well.
	internal static int Strength(Player player, GameData gameData) => player.units.Sum(unit => {
		List<MapUnit> members = unit.ArmyMembers();
		if (members.Count == 0) members = [unit];
		int hp = members.Sum(m => m.hitPointsRemaining);
		int attack = (members.Sum(m => m.unitType.attack) + members.Count / 2) / members.Count;
		int defense = (members.Sum(m => m.unitType.defense) + members.Count / 2) / members.Count;
		bool dugIn = unit.isFortified && unit.IsLandUnit() && unit.location.IsLand();
		int bonus = dugIn ? (int)Math.Round(100 * gameData.fortificationBonus.amount) : 0;
		return 3 * attack * hp + 2 * (defense * hp * (100 + bonus) / 100) + unit.unitType.bombard;
	});

	public static Balance Compare(Player us, Player them, GameData gameData) {
		int ours = Strength(us, gameData), theirs = Strength(them, gameData);
		if (theirs * 4 / 5 > ours) return Balance.Weak;
		return ours * 4 / 5 > theirs ? Balance.Strong : Balance.Average;
	}

	// The strongest land unit that we can build and already field.
	internal static UnitPrototype BestUnit(Player player, GameData gameData) {
		var buildable = player.cities.SelectMany(c => c.ListProductionOptions(gameData)).OfType<UnitPrototype>().ToHashSet();
		int Worth(UnitPrototype type) {
			int worth = 3 * type.attack + 2 * type.defense + type.bombard;
			return worth > 0 ? worth + 2 * type.movement : worth;
		}
		return player.units.Where(u => u.IsLandUnit() && buildable.Contains(u.unitType)).Select(u => u.unitType)
			.Distinct().MaxBy(Worth);
	}

	// The advice on a topic, or null when there is nothing to say.
	public static Advice Advise(GameData gameData, Player us, Player rival, Topic topic) {
		switch (topic) {
			case Topic.Balance:
				if (rival == null) return null;
				return new(Compare(us, rival, gameData) switch {
					Balance.Weak => Counsel.Weak,
					Balance.Strong => Counsel.Strong,
					_ => Counsel.Average
				});
			case Topic.Support:
				if (us.CalculateGoldPerTurn() <= us.cities.Count && Support(us).cost > 0) return new(Counsel.TooCostly);
				return new(Counsel.MoreUnits, Unit: BestUnit(us, gameData));
			case Topic.Barbarians:
				var (camp, city, distance) = gameData.map.barbarianCamps
					.SelectMany(t => us.cities.Where(c => c.location.continent == t.continent)
						.Select(c => (camp: t, city: c, distance: c.location.RankDistanceTo(t))))
					.OrderBy(near => near.distance).FirstOrDefault();
				return camp != null && distance < 10 ? new(Counsel.Camp, Tribe: camp.barbarianTribe, City: city) : null;
			default:
				return Espionage.HasIntelligenceAgency(us) && ForeignRelations.KnownCivs(us, gameData)
					.Any(p => us.IsAtPeaceWith(p) && p.cities.Any(c => c.IsCapital())) ? new(Counsel.SendSpies) : null;
		}
	}

	// The next advice after a topic, going round them all. The last one
	// tried is the topic itself. Support always has something to say.
	public static (Topic topic, Advice advice) NextAdvice(GameData gameData, Player us, Player rival, Topic? after) {
		int topics = Enum.GetValues<Topic>().Length;
		int start = after is Topic t ? (int)t + 1 : 0;
		for (int i = 0; i < topics; i++) {
			var topic = (Topic)((start + i) % topics);
			if (Advise(gameData, us, rival, topic) is Advice advice) return (topic, advice);
		}
		throw new InvalidOperationException("The military advisor is at a loss for words.");
	}
}
