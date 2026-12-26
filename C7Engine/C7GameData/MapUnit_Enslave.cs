using System.Linq;
using C7Engine;

namespace C7GameData;

// Civ3's "Enslave" ability: the Privateer, the Man-O-War and the Javelin
// Thrower.
//
// - A unit with it that wins a battle has one chance in three to turn the
//   loser into a unit of its own (Civilopedia, GCON_Enslavement). It works on
//   attack and on defense, and the chance is not in the editor (players,
//   CivFanatics threads 107253 and 318752).
// - Units of barbarians can be enslaved, but can't enslave (CivFanatics
//   thread 677365).
// - The new unit appears where the winner stands and keeps the loser's
//   nationality, so workers are slaves (thread 107253).
// - The editor lets each unit name its result. The Conquests files leave it
//   unset (-1): ships then make another of themselves (Civilopedia,
//   PRTO_Man-O-War) and land units the "slave" unit of the general rules.
//
// Ours, as we found no source: the new unit can't move until the next turn,
// is healthy, has the default experience, and armies never enslave.
public partial class MapUnit {
	internal const double EnslaveChance = 1.0 / 3;

	private UnitPrototype EnslavedPrototype(GameData gameData) {
		if (unitType.enslaveResult == null && unitType.IsSeaUnit()) return unitType;
		string name = unitType.enslaveResult ?? gameData.rules.SlaveUnit;
		return gameData.unitPrototypes.Find(p => p.name == name);
	}

	internal void RollToEnslave(MapUnit loser) {
		if (!unitType.enslaves || owner.isBarbarians || loser.owner == owner) return;

		GameData gameData = EngineStorage.gameData;
		UnitPrototype type = EnslavedPrototype(gameData);
		// A scenario may pair a ship with a result that can't live at sea.
		if (type == null || (type.IsLandUnit() && !location.IsLand()) || (type.IsSeaUnit() && location.IsLand() && !location.HasCity())) return;
		if (GameData.rng.NextDouble() >= EnslaveChance) return;

		MapUnit slave = gameData.SpawnUnit(owner, type, location);
		slave.nationality = loser.nationality;
		slave.movementPoints.onConsumeAll();
		if (owner.isHuman) {
			new MsgUnitEnslaved(owner.id, unitType.name, type.name, location).send();
		}
	}
}
