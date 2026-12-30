using System.Collections.Generic;
using System.Linq;

namespace C7GameData.Save {
	public class SaveUnitPrototype {
		public enum Flag {
			RotateBeforeAttack,
			CanCarryFootUnitsOnly,
			CanCarryAircraft,
			CanCarryTacticalMissiles,
			LethalLandBombardment,
			LethalSeaBombardment,
			Radar,
			Wheeled,
			Blitz,
			ZoneOfControl,
			FootSoldier,
			AllTerrainAsRoads,
			Amphibious,
			Invisible,
			DetectInvisible,
			HiddenNationality,
			StartsGoldenAge,
			Leader,
			Army,
			SinkInSea,
			SinkInOcean,
			Stealth,
			CruiseMissile,
			NuclearWeapon,
			TacticalMissile,
			ICBM,
			Immobile,
			Draftable,
			King,
			CreateCraters,
			FlagUnit,
			NoSupport,
			StealthAttack,
			Enslave,
			AIOffense,
			AIDefense,
			AINavalTransport,
		}

		public string name { get; set; }
		public string civilopediaEntry { get; set; }
		public Art art { get; set; }
		public int shieldCost { get; set; }
		public int populationCost { get; set; }
		public ID requiredTech { get; set; }
		public int attack { get; set; }
		public int defense { get; set; }
		public int bombard { get; set; }
		public int bombardRange { get; set; }
		public int rateOfFire { get; set; }
		public int movement { get; set; }
		// The BIQ stores the editor's 100% as 1. Older JSON omits this field.
		public float workerStrength { get; set; } = 1f;
		public int capacity { get; set; }
		public int hpBonus { get; set; }
		public int operationalRange { get; set; }
		public int airDefense { get; set; }

		public HashSet<string> producibleBy = [];

		public List<string> upgradesTo;
		public bool unproducible;

		// Assorted boolean flags for the unit prototype. They're stored in
		// this set rather than as booleans to avoid bloating the json file.
		public HashSet<Flag> flags = [];
		public HashSet<string> stealthTargets = [];

		// The unit an enslaved enemy becomes, or null for the default one.
		public string enslaveResult;

		// Terrain keys whose movement cost the unit ignores (a Keshik's hills
		// and mountains): such a square costs it one movement point at most.
		public HashSet<string> ignoredTerrain = [];

		public HashSet<string> categories = new HashSet<string>();

		public HashSet<UnitAction> actions = [];

		public HashSet<string> attributes = new HashSet<string>();

		public HashSet<string> requiredResources = [];

		public HashSet<ID> terraformActions = [];

		public SaveUnitPrototype() { }

		public SaveUnitPrototype(UnitPrototype proto) {
			(name, art, shieldCost, populationCost, unproducible,
			attack, defense, bombard, bombardRange, rateOfFire, movement, capacity, hpBonus) =
			(proto.name, proto.art, proto.shieldCost, proto.populationCost, proto.unproducible,
			 proto.attack, proto.defense, proto.bombard, proto.bombardRange, proto.rateOfFire, proto.movement,
			 proto.capacity, proto.hpBonus);

			civilopediaEntry = proto.civilopediaEntry;
			workerStrength = proto.workerStrength;
			(operationalRange, airDefense) = (proto.operationalRange, proto.airDefense);

			if (proto.requiredTech != null)
				requiredTech = proto.requiredTech.id;

			if (proto.upgradesTo != null)
				upgradesTo = proto.upgradesTo?.Select(x => x.name).OrderBy(x => x).ToList() ?? [];

			categories = new HashSet<string>(proto.categories);
			actions = proto.actions;
			attributes = new HashSet<string>(proto.attributes);
			flags = new HashSet<Flag>(proto.flags);
			stealthTargets = new HashSet<string>(proto.stealthTargets);
			enslaveResult = proto.enslaveResult;
			ignoredTerrain = new HashSet<string>(proto.ignoredTerrain);

			requiredResources = proto.requiredResources.Select(r => r.Key).ToHashSet();
			terraformActions = proto.terraformActions.Select(r => r.Id).ToHashSet();
			producibleBy = proto.producibleBy.Select(r => r.name).ToHashSet();
		}
	}
}
