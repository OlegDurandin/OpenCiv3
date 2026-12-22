using System.Collections.Generic;
using System.Linq;
using C7Engine;

namespace C7GameData;

// Air units don't move over the map. Manual (p.102-103): "they must be based
// in a friendly city or on a Carrier"; "You assign them to specific
// missions", whose target "must be inside the unit's operational range";
// "Assigned missions take one turn to complete." The Civilopedia
// (GCON_Air_Missions) gives the rebase range: six times the operational
// range. How the missions are met in the air is in AirDefense. Airfields
// (see Airfields) are bases too, and a plane in a port can go aboard a
// carrier there, or leave it, by re-basing to its own square.
public partial class MapUnit {
	// A fighter on air superiority stays on it, like a fortified unit, until
	// it is given other orders, and intercepts enemy planes bombing nearby.
	public bool onAirSuperiority { get; set; }

	// It intercepts at most once between two of its turns (Civ3 FAQ, quoted
	// by Ozymandias on CivFanatics: "can't intercept more than once per
	// turn (even if it wins)").
	public bool hasInterceptedThisTurn;

	public const int RebaseRangeFactor = 6;

	// The carrier the plane is based on, if any.
	public MapUnit AirBaseCarrier() {
		return loadedOnUnitId == null ? null : location.unitsOnTile.FirstOrDefault(u => u.id == loadedOnUnitId);
	}

	// Whether the plane has its whole turn for a mission.
	public bool CanFlyMission() {
		return IsAirUnit() && !IsInArmy() && movementPoints.canMove && !hasAttackedThisTurn
			&& movementPoints.remaining >= MaxMovementPoints();
	}

	public bool HasAirMission(UnitAction mission) {
		return IsAirUnit() && unitType.actions.Contains(mission);
	}

	public bool InOperationalRange(Tile tile) {
		return Tile.IsTileValid(tile) && location.DistanceTo(tile) <= unitType.operationalRange;
	}

	// Recon: the plane flies over the square and sees what is there and
	// around it. How far it sees is ours; Civ3's sources don't say.
	public bool CanReconTile(Tile tile) {
		return HasAirMission(UnitAction.Recon) && CanFlyMission() && InOperationalRange(tile) && tile != location;
	}

	public void Recon(Tile tile) {
		if (!CanReconTile(tile)) {
			return;
		}
		Wake();
		EndMission();
		owner.tileKnowledge.AddTilesToKnown(tile.GetTilesWithinRankDistance(1).Where(Tile.IsTileValid), recomputeActiveTiles: true);
	}

	public bool CanStartAirSuperiority() {
		return HasAirMission(UnitAction.AirSuperiority) && !onAirSuperiority && movementPoints.canMove;
	}

	public void StartAirSuperiority() {
		if (!CanStartAirSuperiority()) {
			return;
		}
		Wake();
		onAirSuperiority = true;
		movementPoints.onConsumeAll();
	}

	// The defensive range: "half of its operational range" (manual).
	public int InterceptRange() {
		return unitType.operationalRange / 2;
	}

	// A plane can be based in one of its owner's cities, or on one of its
	// carriers with room for it.
	public bool CanRebaseTo(Tile tile) {
		if (!HasAirMission(UnitAction.Rebase) || !CanFlyMission() || !Tile.IsTileValid(tile)) {
			return false;
		}
		if (tile == location) {
			return IsLoaded() ? IsOurBase(tile) : CarrierWithRoomOn(tile) != null;
		}
		if (location.DistanceTo(tile) > RebaseRangeFactor * unitType.operationalRange) {
			return false;
		}
		return IsOurBase(tile) || CarrierWithRoomOn(tile) != null;
	}

	// Our city, or our airfield.
	private bool IsOurBase(Tile tile) {
		return (tile.HasCity() && tile.cityAtTile.owner == owner) || tile.IsAirfieldOf(owner);
	}

	// The squares a plane of the player can be based on.
	public static IEnumerable<Tile> AirBases(Player player) {
		return player.cities.Select(c => c.location)
			.Concat(player.units.Where(u => u.unitType.canCarryAircraft && Tile.IsTileValid(u.location)).Select(u => u.location))
			.Concat(EngineStorage.gameData.map.tiles.Where(t => t.IsAirfieldOf(player)))
			.Distinct();
	}

	private MapUnit CarrierWithRoomOn(Tile tile) {
		return tile.unitsOnTile.FirstOrDefault(u => u.owner == owner && u.unitType.canCarryAircraft && !u.IsFull());
	}

	public void Rebase(Tile tile) {
		if (!CanRebaseTo(tile)) {
			return;
		}
		Wake();
		MapUnit carrier = tile == location ? (IsLoaded() ? null : CarrierWithRoomOn(tile))
			: IsOurBase(tile) ? null : CarrierWithRoomOn(tile);
		LeaveParatroops();
		location.unitsOnTile.Remove(this);
		previousLocation = location;
		location = tile;
		tile.unitsOnTile.Add(this);
		loadedOnUnitId = carrier?.id;
		EndMission();
		owner.tileKnowledge.AddTileToKnown(tile, recomputeActiveTiles: true);
	}

	// Bombing is a bombardment from the air (manual p.109: "the bombing
	// attacks of fighters and bombers work in much the same way").
	public bool CanBombTile(Tile tile) {
		return HasAirMission(UnitAction.Bombing) && CanBombardTile(tile);
	}

	// Precision bombing needs Smart Weapons (manual p.103) and targets the
	// buildings of a city, then its people.
	public bool CanPrecisionBombTile(Tile tile) {
		// The garrison does not matter: the strike is at the buildings.
		return HasAirMission(UnitAction.PrecisionBombing) && KnowsSmartWeapons() && tile.HasCity()
			&& tile.cityAtTile.owner != owner && CanBombardTile(tile);
	}

	private bool KnowsSmartWeapons() {
		GameData gameData = EngineStorage.gameData;
		Tech smartWeapons = gameData?.techs.FirstOrDefault(t => t.CivilopediaEntry == "TECH_Smart_Weapons");
		return smartWeapons != null && owner.knownTechs.Contains(smartWeapons.id);
	}

	// A mission takes the plane's turn.
	private void EndMission() {
		hasAttackedThisTurn = true;
		movementPoints.onConsumeAll();
	}

	private IEnumerable<UnitAction> AvailableAirMissions() {
		if (!IsAirUnit()) {
			yield break;
		}
		if (HasAirMission(UnitAction.Bombing) && CanFlyMission()) {
			yield return UnitAction.Bombing;
		}
		if (HasAirMission(UnitAction.PrecisionBombing) && CanFlyMission() && KnowsSmartWeapons()) {
			yield return UnitAction.PrecisionBombing;
		}
		if (HasAirMission(UnitAction.Recon) && CanFlyMission()) {
			yield return UnitAction.Recon;
		}
		if (CanStartAirSuperiority()) {
			yield return UnitAction.AirSuperiority;
		}
		if (CanAirdrop()) {
			yield return UnitAction.Airdrop;
		}
		if (HasAirMission(UnitAction.Rebase) && CanFlyMission()) {
			yield return UnitAction.Rebase;
		}
	}
}
