using C7GameData;
using ConvertCiv3Media;
using Godot;
using System;
using System.Collections.Generic;
using BiqData = QueryCiv3.BiqData;

// The small leader portraits (the art\advisors\*_all.pcx sheets): a column
// per era and a row per mood, happy, neutral and angry. A leader looks at
// the viewer according to its attitude (our mapping): happy when polite or
// gracious, angry when furious or at war, neutral otherwise.
public static class LeaderHead {
	private static readonly Dictionary<(string key, int era), string> defaultFlics = new();
	private static string loadedRules;
	private static (string path, Mood mood, ImageTexture texture) lastPortrait;

	// Older saves and the bundled rules have just the small advisor sheet.
	private static string PortraitPath(Civilization civ, int era) {
		if (civ.leaderFlics != null && era < civ.leaderFlics.Length) return civ.leaderFlics[era];
		string rules = GamePaths.DefaultBicPath;
		if (loadedRules != rules) {
			defaultFlics.Clear();
			loadedRules = rules;
			var biq = BiqData.LoadFile(rules);
			for (int i = 0; i < biq.Race.Length; i++) {
				for (int e = 0; e < biq.RaceEra.GetLength(1); e++) {
					defaultFlics[(biq.Race[i].CivilopediaEntry.ToUpperInvariant(), e)] = biq.RaceEra[i, e].ForwardFilename;
				}
			}
		}
		return defaultFlics.GetValueOrDefault((civ.civilopediaEntry?.ToUpperInvariant(), era));
	}

	public static ImageTexture DiplomaticPortrait(Player leader, Player viewer, GameData data) {
		try {
			string file = PortraitPath(leader.civilization, Math.Max(0, leader.EraIndex()));
			if (!string.IsNullOrWhiteSpace(file)) {
				string path = Util.Civ3MediaPath(file);
				Mood mood = MoodOf(leader, viewer, data);
				if (lastPortrait.path == path && lastPortrait.mood == mood) return lastPortrait.texture;
				// The forward sequence runs from friendly to angry. Keep just
				// the displayed portrait when moving between diplomacy screens.
				var flic = new Flic(path);
				int frame = (flic.FramesPerAnimation - 1) * ((int)mood + 1) / 4;
				byte[] pixels = flic.Images[0, frame];
				// All 256 colours are opaque, including the unit tint slots.
				byte[] rgb = new byte[pixels.Length * 3];
				for (int i = 0; i < pixels.Length; ++i) {
					for (int c = 0; c < 3; ++c) rgb[i * 3 + c] = flic.Palette[pixels[i], c];
				}
				using var image = Image.CreateFromData(flic.Width, flic.Height, false, Image.Format.Rgb8, rgb);
				lastPortrait = (path, mood, ImageTexture.CreateFromImage(image));
				return lastPortrait.texture;
			}
		} catch (Exception ex) {
			LogManager.ForContext<Diplomacy>().Warning("Using advisor portrait for {Leader}: {Reason}", leader.civilization.leader, ex.Message);
		}
		return Load(leader, viewer, data);
	}

	public enum Mood { Happy = 0, Neutral = 1, Angry = 2 }

	// What the leader_heads texture config maps to a portrait.
	public record struct MoodKey {
		public Player player;
		public int mood;
	}

	public static Mood MoodOf(Player leader, Player viewer, GameData gameData) {
		if (leader.isHuman || viewer == null || leader == viewer) {
			return Mood.Neutral;
		}
		if (PlayerRelationship.AtWar(leader, viewer)) {
			return Mood.Angry;
		}
		return Attitude.Of(leader, viewer, gameData) switch {
			Attitude.Band.Gracious or Attitude.Band.Polite => Mood.Happy,
			Attitude.Band.Furious => Mood.Angry,
			_ => Mood.Neutral,
		};
	}

	public static ImageTexture Load(Player leader, Player viewer, GameData gameData) {
		return TextureLoader.Load("leader_heads", new MoodKey { player = leader, mood = (int)MoodOf(leader, viewer, gameData) });
	}
}
