namespace C7GameData {
	public class CityResident {
		public CitizenType citizenType;

		// Only relevant if citizenType.IsDefaultCitizen == true
		public Tile tileWorked = Tile.NONE;
		public Civilization nationality;
		public City city;
		// Only shows: half the faces are women's, as in Civ3.
		public bool woman;

		// A resister refuses to work under its city's new owner: it works no
		// tile, eats nothing and has no mood. See Resistance.
		public bool isResisting;

		// A citizen working a tile, or able to: a default citizen who isn't
		// resisting.
		public bool IsLaborer => citizenType.IsDefaultCitizen && !isResisting;

		// Only relevant if citizenType.IsDefaultCitizen == true
		public enum Mood {
			Happy,
			Content,
			Unhappy
		};
		public Mood mood;
		// An imported mid-turn snapshot is valid until the next mood update.
		internal bool hasImportedMood;
	}
}
