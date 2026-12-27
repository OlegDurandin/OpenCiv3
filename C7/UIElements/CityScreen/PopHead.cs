using Godot;
using System;
using C7GameData;

// A utility class for rendering pop heads.
public class PopHead {
	public record struct TextureKey {
		public CityResident cityResident;
		public int eraNum;
		// Five regions (American, European, Mediterranean, Mid East, Asian),
		// first the men, then the women.
		public int face;
		public bool woman;
	}

	public const int HEAD_SIZE = 48;

	public static ImageTexture GetTexture(CityResident cityResident, int eraNum) {
		return TextureLoader.Load("popheads", new TextureKey() {
			cityResident = cityResident, eraNum = eraNum, woman = cityResident.woman,
			face = Math.Clamp(cityResident.nationality?.cultureGroup?.index ?? 0, 0, 4) + (cityResident.woman ? 5 : 0),
		});
	}
}
