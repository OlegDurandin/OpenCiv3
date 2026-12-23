using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using Serilog;

namespace C7GameData {
	using System;
	using System.Linq;
	using C7Engine;
	using Save;

	public enum UnitAction {
		BuildCity,
		Bombard,
		Hold,
		Wait,
		Fortify,
		Disband,
		Goto,
		Explore,
		Automate,
		Load,
		Unload,
		BuildArmy,
		HurryBuilding,
		ScienceAge,
		// The missions of air units.
		Bombing,
		Recon,
		AirSuperiority,
		Rebase,
		PrecisionBombing,
		// Civ3's "Automate Worker (Pollution Only)", Shift-D: not in the BIQ,
		// open to any automatable worker that can clear damage.
		AutomatePollution,
		Pillage,
		Upgrade,
		Sentry,
		// Not a BIQ order: any unit that can stand sentry can do it.
		SentryEnemyOnly,
		// Flying a land unit between two of our cities with airports.
		Airlift,
		// A paratrooper's jump, or a helicopter carrying its troops, to a
		// square within its operational range.
		Airdrop,
		// A worker's colony on a resource outside our borders, and a
		// worker or settler adding itself to a city (see Colonies).
		BuildColony,
		JoinCity,
	}

	public struct ItemContext(UnitPrototype proto, Player player) {
		public UnitPrototype proto = proto;
		public Player player = player;
	}

	// A container for all the art for this unit
	public struct Art {
		public MainArt mainArt;
		public ThumbNailArt thumbnailArt;
		public PediaArt pediaArt;
	}

	// the main art contains the Animation art folder path for the unit
	public struct MainArt {
		public string defaultName;
		public Dictionary<string, string> variations;
	}
	// the thumbnail art contains the index to the small unit icons used in city screen production, etc
	public struct ThumbNailArt {
		public int defaultIndex;
		public Dictionary<string, int> variations;
	}
	// the icons being used by the civilopedia and also other places like the Science Advisor
	public struct PediaArt {
		public string small;
		public string large;
	}

	/**
	 * The prototype for a unit, which defines the characteristics of a unit.
	 * For example, a Spearman might have 1 attack, 2 defense, and 1 movement.
	 **/
	public class UnitPrototype : IProducible {
		public string name { get; set; }
		public string civilopediaEntry { get; set; }
		public Art art { get; set; }
		public int shieldCost { get; set; }
		public int populationCost { get; set; }
		public Tech requiredTech { get; set; }
		public int attack { get; set; }
		public int defense { get; set; }
		public int bombard { get; set; }
		public int bombardRange { get; set; }
		public int rateOfFire { get; set; }
		public int movement { get; set; }
		public int capacity { get; set; }
		public int hpBonus { get; set; }
		// How far an air unit flies from its base on a mission.
		public int operationalRange { get; set; }
		// How well a unit shoots down planes bombing its square; Civ3 counts
		// a tenth of this figure.
		public int airDefense { get; set; }
		public HashSet<Civilization> producibleBy { get; set; } = [];
		public List<UnitPrototype> upgradesTo = [];
		public bool unproducible;
		public HashSet<SaveUnitPrototype.Flag> flags = [];
		public bool rotateBeforeAttack {
			get => flags.Contains(SaveUnitPrototype.Flag.RotateBeforeAttack);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.RotateBeforeAttack);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.RotateBeforeAttack);
				}
			}
		}

		public bool isLandBombardmentLethal {
			get => flags.Contains(SaveUnitPrototype.Flag.LethalLandBombardment);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.LethalLandBombardment);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.LethalLandBombardment);
				}
			}
		}
		public bool isSeaBombardmentLethal {
			get => flags.Contains(SaveUnitPrototype.Flag.LethalSeaBombardment);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.LethalSeaBombardment);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.LethalSeaBombardment);
				}
			}
		}
		public bool hasRadar {
			get => flags.Contains(SaveUnitPrototype.Flag.Radar);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.Radar);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.Radar);
				}
			}
		}

		// Winning combat against another civ's unit with this flag starts the owner's golden age.
		public bool startsGoldenAge {
			get => flags.Contains(SaveUnitPrototype.Flag.StartsGoldenAge);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.StartsGoldenAge);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.StartsGoldenAge);
				}
			}
		}

		// Wheeled units cannot enter terrain that Civ3 marks as impassable to
		// wheeled units (mountains, jungle, marsh and volcano in the base game).
		public bool wheeled {
			get => flags.Contains(SaveUnitPrototype.Flag.Wheeled);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.Wheeled);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.Wheeled);
				}
			}
		}

		// Units with the Civ3 "Blitz" ability (tanks, cossacks, armies, ...)
		// may attack more than once per turn; all others get one attack.
		public bool blitz {
			get => flags.Contains(SaveUnitPrototype.Flag.Blitz);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.Blitz);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.Blitz);
				}
			}
		}

		// Units with a zone of control get a free shot at enemies passing by
		// (see MapUnit_ZoneOfControl.cs).
		public bool zoneOfControl {
			get => flags.Contains(SaveUnitPrototype.Flag.ZoneOfControl);
			set {
				if (value) {
					flags.Add(SaveUnitPrototype.Flag.ZoneOfControl);
				} else {
					flags.Remove(SaveUnitPrototype.Flag.ZoneOfControl);
				}
			}
		}

		private void SetFlag(SaveUnitPrototype.Flag flag, bool value) {
			if (value) {
				flags.Add(flag);
			} else {
				flags.Remove(flag);
			}
		}

		// Foot soldiers are the only units that transports flagged
		// "Transports Only Foot Units" can carry.
		public bool footSoldier {
			get => flags.Contains(SaveUnitPrototype.Flag.FootSoldier);
			set => SetFlag(SaveUnitPrototype.Flag.FootSoldier, value);
		}
		public bool canCarryAircraft {
			get => flags.Contains(SaveUnitPrototype.Flag.CanCarryAircraft);
			set => SetFlag(SaveUnitPrototype.Flag.CanCarryAircraft, value);
		}

		// Stealth planes are rarely intercepted.
		public bool stealth {
			get => flags.Contains(SaveUnitPrototype.Flag.Stealth);
			set => SetFlag(SaveUnitPrototype.Flag.Stealth, value);
		}

		// Missiles are spent in their one strike (manual p.104).
		public bool cruiseMissile {
			get => flags.Contains(SaveUnitPrototype.Flag.CruiseMissile);
			set => SetFlag(SaveUnitPrototype.Flag.CruiseMissile, value);
		}

		// Nuclear weapons need the Manhattan Project, see NuclearStrike.
		public bool nuclearWeapon {
			get => flags.Contains(SaveUnitPrototype.Flag.NuclearWeapon);
			set => SetFlag(SaveUnitPrototype.Flag.NuclearWeapon, value);
		}

		// The unit a city may draft its citizens into (the editor's Draft flag).
		public bool draftable {
			get => flags.Contains(SaveUnitPrototype.Flag.Draftable);
			set => SetFlag(SaveUnitPrototype.Flag.Draftable, value);
		}

		// A civilization's king, whose death ends it under regicide (the
		// editor's King flag; see Regicide).
		public bool isKing {
			get => flags.Contains(SaveUnitPrototype.Flag.King);
			set => SetFlag(SaveUnitPrototype.Flag.King, value);
		}

		// Tactical missiles ride the transports that carry tactical missiles.
		public bool tacticalMissile {
			get => flags.Contains(SaveUnitPrototype.Flag.TacticalMissile);
			set => SetFlag(SaveUnitPrototype.Flag.TacticalMissile, value);
		}

		public bool canCarryTacticalMissiles {
			get => flags.Contains(SaveUnitPrototype.Flag.CanCarryTacticalMissiles);
			set => SetFlag(SaveUnitPrototype.Flag.CanCarryTacticalMissiles, value);
		}

		// An ICBM strikes anywhere in the world.
		public bool icbm {
			get => flags.Contains(SaveUnitPrototype.Flag.ICBM);
			set => SetFlag(SaveUnitPrototype.Flag.ICBM, value);
		}

		// An immobile unit never leaves the square it was built on.
		public bool immobile {
			get => flags.Contains(SaveUnitPrototype.Flag.Immobile);
			set => SetFlag(SaveUnitPrototype.Flag.Immobile, value);
		}

		public bool canCarryFootUnitsOnly {
			get => flags.Contains(SaveUnitPrototype.Flag.CanCarryFootUnitsOnly);
			set => SetFlag(SaveUnitPrototype.Flag.CanCarryFootUnitsOnly, value);
		}

		// Explorers "move through any terrain as easily as along a road".
		// Units with it never release barbarians from goody huts.
		public bool allTerrainAsRoads {
			get => flags.Contains(SaveUnitPrototype.Flag.AllTerrainAsRoads);
			set => SetFlag(SaveUnitPrototype.Flag.AllTerrainAsRoads, value);
		}

		// Only amphibious units (marines) can attack from a ship onto land.
		public bool amphibious {
			get => flags.Contains(SaveUnitPrototype.Flag.Amphibious);
			set => SetFlag(SaveUnitPrototype.Flag.Amphibious, value);
		}

		// Invisible units (submarines) can only be seen by their owner and by
		// units with the Detect Invisible ability (see MapUnit_Invisibility.cs).
		public bool invisible {
			get => flags.Contains(SaveUnitPrototype.Flag.Invisible);
			set => SetFlag(SaveUnitPrototype.Flag.Invisible, value);
		}
		public bool detectInvisible {
			get => flags.Contains(SaveUnitPrototype.Flag.DetectInvisible);
			set => SetFlag(SaveUnitPrototype.Flag.DetectInvisible, value);
		}

		// Civ3's "Hidden Nationality" (the Privateer): the unit can fight, and be
		// fought, without a declaration of war. See MapUnit_HiddenNationality.
		public bool hiddenNationality {
			get => flags.Contains(SaveUnitPrototype.Flag.HiddenNationality);
			set => SetFlag(SaveUnitPrototype.Flag.HiddenNationality, value);
		}

		// Civ3's military great leader: born when an elite unit wins a battle,
		// it can hurry a building or create an army. See MapUnit_Leader.
		public bool isLeader {
			get => flags.Contains(SaveUnitPrototype.Flag.Leader);
			set => SetFlag(SaveUnitPrototype.Flag.Leader, value);
		}

		// Civ3's army: a container that units are loaded into, which then
		// moves and fights as one. See MapUnit_Army.
		public bool isArmy {
			get => flags.Contains(SaveUnitPrototype.Flag.Army);
			set => SetFlag(SaveUnitPrototype.Flag.Army, value);
		}

		// Early ships (Galley, Caravel, ...) that may sink if they end their
		// turn on a sea or an ocean square. See MapUnit_Sinking.
		public bool sinksInSea {
			get => flags.Contains(SaveUnitPrototype.Flag.SinkInSea);
			set => SetFlag(SaveUnitPrototype.Flag.SinkInSea, value);
		}
		public bool sinksInOcean {
			get => flags.Contains(SaveUnitPrototype.Flag.SinkInOcean);
			set => SetFlag(SaveUnitPrototype.Flag.SinkInOcean, value);
		}

		public HashSet<string> categories = new HashSet<string>();

		public HashSet<UnitAction> actions = [];

		public HashSet<string> attributes = new HashSet<string>();

		public HashSet<Resource> requiredResources { get; set; } = [];

		public HashSet<Terraform> terraformActions = [];

		// terraformActions.Count > 0 is not enough, as for example the Crusader unit can build a Fortress
		public bool isWorker => terraformActions.Count > 0 && actions.Contains(UnitAction.Automate);
		public bool isSettler => actions.Contains(UnitAction.BuildCity);


		public UnitPrototype() { }

		public UnitPrototype(SaveUnitPrototype proto, IEnumerable<Terraform> terraforms) {
			(name, art, shieldCost, populationCost)
				= (proto.name, proto.art, proto.shieldCost, proto.populationCost);

			civilopediaEntry = proto.civilopediaEntry;

			(attack, defense, bombard, bombardRange, rateOfFire)
				= (proto.attack, proto.defense, proto.bombard, proto.bombardRange, proto.rateOfFire);

			(movement, capacity, hpBonus, unproducible) =
				(proto.movement, proto.capacity, proto.hpBonus, proto.unproducible);
			(operationalRange, airDefense) = (proto.operationalRange, proto.airDefense);

			categories = new HashSet<string>(proto.categories);
			actions = proto.actions;
			attributes = new HashSet<string>(proto.attributes);
			flags = new HashSet<SaveUnitPrototype.Flag>(proto.flags);

			terraformActions = proto.terraformActions.Select(id => terraforms.First(t => t.Id == id)).ToHashSet();
		}

		public int ShieldCost(Player player, float costFactor) {
			return (int)(shieldCost * costFactor);
		}

		public bool IsLandUnit() {
			return categories.Contains("Land");
		}

		public bool IsSeaUnit() {
			return categories.Contains("Sea");
		}

		public bool IsAirUnit() {
			return categories.Contains("Air");
		}

		public override string ToString() {
			return $"{name} ({attack}/{defense}/{movement})";
		}

		public double BaseStrength(CombatRole role) {
			switch (role) {
				case CombatRole.Attack: return attack;
				case CombatRole.Defense: return defense;
				case CombatRole.Bombard: return bombard;
				case CombatRole.BombardDefense: return defense;
				case CombatRole.DefensiveBombard: return bombard;
				case CombatRole.DefensiveBombardDefense: return defense;
				default: throw new ArgumentOutOfRangeException("Invalid CombatRole");
			}
		}

		public MapUnit GetInstance(ID id, UnitPrototype proto, Player owner, Civilization nationality = null, Tile location = null, TileDirection facingDirection = TileDirection.SOUTHWEST, int hitPoints = 3) {
			MapUnit instance = new MapUnit(id);
			instance.unitType = proto;
			instance.name = proto.name;
			instance.hitPointsRemaining = hitPoints;    //todo: make this configurable
			instance.owner = owner;
			if (nationality != null)
				instance.nationality = nationality;
			else
				instance.nationality = owner.civilization;
			instance.location = location;

			instance.movementPoints.reset(movement);
			return instance;
		}

		/// Immediate upgrade target, given a civilization.
		private UnitPrototype GetUnitUpgrade(Civilization civ) {
			var match = upgradesTo.Where(x => x.producibleBy.Contains(civ)).ToList();
			if (match.Count > 1)
				Log.Warning($"Unexpected upgrade chain: more than one valid target for upgrading {name} with {civ.name}.");
			return match.FirstOrDefault();
		}

		/// The upgrade chain: a unit upgrade series as an ordered collection of unit prototypes,
		/// for a particular civilization, starting from this unit.
		///
		/// Note: must be unique and stable: in-game every unit has at most one direct upgrade target.
		private List<UnitPrototype> GetUpgradeChain(Civilization civ) {
			var chain = new List<UnitPrototype>();
			var current = this.GetUnitUpgrade(civ);
			while (current != null) {
				chain.Add(current);
				current = current.GetUnitUpgrade(civ);
			}
			return chain;
		}

		/// Whether a given city can produce this unit, given available resources.
		public bool CanProduce(City city, HashSet<Resource> accessibleResources) {
			var civ = city.owner.civilization;
			if (this.isArmy) {
				return this.CanProduceArmyIn(city) && this.MeetsProductionRequirements(city, accessibleResources);
			}
			return this.IsAvailableTo(civ)
				   && this.MeetsProductionRequirements(city, accessibleResources)
				   && !this.IsUnitObsolete(city, accessibleResources);
		}

		/// Armies can't be built like other units: only in a city with a building that allows it (the Military Academy).
		private bool CanProduceArmyIn(City city) {
			return this.producibleBy.Contains(city.owner.civilization)
				&& city.GetBuildings().Any(cb => !cb.building.IsObsolete(city.owner) && cb.building.HasWonderFlag(SaveBuilding.WonderFlag.AllowsBuildArmy));
		}

		/// Whether a Civ could build this unit, if it had a suitable city and necessary resources.
		private bool IsAvailableTo(Civilization civ) {
			return !this.unproducible && this.producibleBy.Contains(civ);
		}

		/// Whether this unit can be built in this city (by the owner), given this particular set of resources.
		private bool MeetsProductionRequirements(City city, HashSet<Resource> accessibleResources) {
			if (!city.owner.HasRequiredTechnology(this)) {
				return false;
			}

			if (this.IsSeaUnit() && !city.location.NeighborsWater()) {
				return false;
			}

			if (!this.requiredResources.All(accessibleResources.Contains)) {
				return false;
			}

			// Nobody builds nuclear weapons until someone completes the
			// Manhattan Project (Civilopedia).
			if (this.nuclearWeapon && !NuclearStrike.NuclearWeaponsAllowed(EngineStorage.gameData)) {
				return false;
			}

			return true;
		}

		/// A unit is obsolete if a unit in its upgrade chain can be produced (in this city
		/// with the given resources).
		///
		/// "AllowLesserUnitProduction" removes unit obsolescence.
		private bool IsUnitObsolete(City city, HashSet<Resource> accessibleResources) {
			// A unit that triggers a golden age is never obsolete if the player has not yet had GA
			if (this.startsGoldenAge && !city.owner.HasHadGA) return false;

			if (EngineStorage.gameData.rules.AllowLesserUnitProduction) return false;

			if (this.GetProducibleUpgrade(city, accessibleResources) == null) return false;

			return true;
		}

		/// The "true" upgrade for any given in-game unit. The unique unit prototype available to
		/// this unit for this civ, in this city, with the given resources.
		public UnitPrototype GetProducibleUpgrade(City city, HashSet<Resource> accessibleResources) {
			var civ = city.owner.civilization;

			var unitUpgradeChain = this.GetUpgradeChain(civ);
			if (!unitUpgradeChain.Any())
				return null;

			// We expand the upgrade chain with "siblings", units that join the chain from nearby "branches"
			var potentialUnits = this.GetUnitsThatUpgradeTo(this.upgradesTo);
			var units = unitUpgradeChain.Union(potentialUnits);

			// Filter down to units we can produce
			var producibleUnits = units.Where(uu =>
				uu.MeetsProductionRequirements(city, accessibleResources)
				&& uu.producibleBy.Contains(civ)
			).ToList();

			// Select the best unit we can upgrade to. Say we are upgrading a Warrior: if Medieval Infantry
			// is available, we don't want to upgrade to a mere Swordsman.
			var unitUpgrade = SortInUpgradeOrder(producibleUnits).LastOrDefault();

			return unitUpgrade;
		}

		// For example, if we want to check if the Trebuchet is obsolete for the Koreans,
		// what we can do, because we don't want to hardcode anywhere that
		// the Hwacha is the "replacement" to the Cannon (which is Trebuchet's upgrade)
		// we can check if the upgrade (Artillery) of the upgrade (Cannon) of our unit (Trebuchet)
		// has other units that upgrade to it and are available to the Koreans.
		// This is how we get that, since we can build a Hwacha,
		// which upgrades to Artillery, that the Trebuchet is obsolete.
		private List<UnitPrototype> GetUnitsThatUpgradeTo(ICollection<UnitPrototype> units) {
			var unitProtos = EngineStorage.gameData.unitPrototypes;

			HashSet<UnitPrototype> upgradeUpgrades = (units ?? [])
				.SelectMany(x => x.upgradesTo ?? [])
				.ToHashSet();

			List<UnitPrototype> allUnits = unitProtos.Where(p
					=> (p.upgradesTo ?? []).Intersect(upgradeUpgrades).Any())
				.Except([this])
				.ToList();

			return allUnits;
		}

		/// Sort by the upgrade relation: if a upgrades to b, a is "smaller than" b
		private List<UnitPrototype> SortInUpgradeOrder(IEnumerable<UnitPrototype> units) {
			var sorted = units.ToList();
			sorted.Sort((a, b) => {
				if (a.upgradesTo.Contains(b)) return -1;
				if (b.upgradesTo.Contains(a)) return 1;
				return 0;
			});
			return sorted;
		}
	}
}
