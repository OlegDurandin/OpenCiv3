using C7GameData;
using Godot;

// The small leader portraits (the art\advisors\*_all.pcx sheets): a column
// per era and a row per mood, happy, neutral and angry. A leader looks at
// the viewer according to its attitude (our mapping): happy when polite or
// gracious, angry when furious or at war, neutral otherwise.
public static class LeaderHead {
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
