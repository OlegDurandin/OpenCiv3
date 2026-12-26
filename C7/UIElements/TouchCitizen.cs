using C7GameData;
using System.Linq;

// Keep the exact assignment under the finger. A specialist or a different
// laborer must never be picked as a substitute on release.
internal sealed record TouchCitizen(City City, CityResident Resident, Tile From) {
	internal static TouchCitizen Pick(Player owner, City city, Tile tile) =>
		Tile.IsTileValid(tile) && city?.owner == owner && tile.personWorkingTile is { IsLaborer: true } resident
		&& resident.city == city && resident.tileWorked == tile && city.residents.Contains(resident)
			? new(city, resident, tile) : null;

	private bool IsCurrent(Player owner) =>
		City.owner == owner && Resident.city == City && City.residents.Contains(Resident)
		&& !Resident.isResisting && Resident.tileWorked == From &&
		(From == Tile.NONE ? !Resident.citizenType.IsDefaultCitizen : Pick(owner, City, From) == this);

	internal bool Specialize(GameData data, Player owner, CitizenType type) {
		if (!IsCurrent(owner) || type == Resident.citizenType || !owner.GetKnownSpecialists(data).Contains(type))
			return false;
		// Release the worked tile through the ordinary city order, then
		// choose the requested job instead of cycling through the others.
		if (From != Tile.NONE && !City.TryAssignCitizen(data, owner, From)) return false;
		Resident.citizenType = type;
		City.SetGovernor(data, GovernorFocus.Manual);
		return true;
	}

	internal bool Allows(Player owner, Tile tile) => Tile.IsTileValid(tile) && tile != From
		&& tile.personWorkingTile == null && IsCurrent(owner) && City.GetWorkableTiles().Contains(tile);

	internal bool Move(GameData data, Player owner, Tile tile) {
		if (!Allows(owner, tile)) return false;
		if (From == Tile.NONE) {
			var laborer = data.citizenTypes.FirstOrDefault(t => t.IsDefaultCitizen);
			if (laborer == null) return false;
			Resident.citizenType = laborer;
		} else {
			From.personWorkingTile = null;
		}
		Resident.tileWorked = tile;
		tile.personWorkingTile = Resident;
		City.SetGovernor(data, GovernorFocus.Manual);
		return true;
	}
}
