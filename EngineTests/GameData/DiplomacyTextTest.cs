using System;
using C7GameData;
using Xunit;
using static C7GameData.DiplomacyText;

public class DiplomacyTextTest {
	private const string Sample =
		";\tDiplomacy\n" +
		"\n" +
		"; $PLAYER0 = player's name\n" +
		"; $CIVNAME1 = player's civ\n" +
		"; $AI2 = AI's name\n" +
		"; $CIVADJ3 = AI's people (ADJ)\n" +
		"#GREETINGS\n" +
		"#civ 1\n" +
		"#power 0\n" +
		"#mood 0\n" +
		"#random 2\n" +
		"Hello, $PLAYER0 of $CIVNAME1.\n" +
		"$AI2 greets you.\n" +
		"The $CIVADJ3 people greet you.\n" +
		"$AI2 of the second civ.\n" +
		"\n" +
		"; $PLAYER0 = player's name\n" +
		"#WAR \n" +
		"#civ 0\n" +
		"#power 1\n" +
		"#mood 1\n" +
		"#random 1\n" +
		"weak friendly\n" +
		"weak neutral\n" +
		"weak hostile\n" +
		"even friendly\n" +
		"even neutral\n" +
		"even hostile\n" +
		"strong friendly\n" +
		"strong neutral\n" +
		"Strong hostile, $PLAYER0.\n" +
		"\n" +
		"; $GIVE0 = item player wants to trade.\n" +
		"#ASK\n" +
		"#civ 0\n" +
		"#power 0\n" +
		"#mood 0\n" +
		"#random 1\n" +
		"What for $GIVE0?\n";

	private static string Fill(string word, Role role) => role switch {
		Role.PlayerName => "Oleg",
		Role.PlayerCiv => "Rome",
		Role.AIName => "Cleopatra",
		Role.AIPeople => "Egyptian",
		_ => null,
	};

	[Fact]
	public void TheSectionsAreReadWithTheirLayout() {
		DiplomacyText text = Parse(Sample);

		Section greetings = text.Sections["GREETINGS"];
		Assert.True(greetings.ByCiv);
		Assert.False(greetings.ByPower);
		Assert.Equal(2, greetings.Random);
		Assert.Equal(4, greetings.Lines.Count);
		Assert.Equal(Role.PlayerName, greetings.Roles[0]);
		Assert.Equal(Role.AIPeople, greetings.Roles[3]);

		Section war = text.Sections["WAR"];
		Assert.True(war.ByPower);
		Assert.True(war.ByMood);
		Assert.Single(war.Roles);
		Assert.Equal(["even hostile"], war.Choices(0, Even, Hostile));
		Assert.Equal(["strong friendly"], war.Choices(5, Stronger, Friendly));
	}

	[Fact]
	public void ACivPicksFromItsOwnBlock() {
		DiplomacyText text = Parse(Sample);

		Assert.Equal(["The $CIVADJ3 people greet you.", "$AI2 of the second civ."],
			text.Sections["GREETINGS"].Choices(1, Even, Neutral));
		// Civs past the end of the file use the first block.
		Assert.Equal(["Hello, $PLAYER0 of $CIVNAME1.", "$AI2 greets you."],
			text.Sections["GREETINGS"].Choices(7, Even, Neutral));
	}

	[Fact]
	public void ThePlaceholdersAreFilledIn() {
		DiplomacyText text = Parse(Sample);

		string line = text.Pick("WAR", 0, Stronger, Hostile, new Random(1), Fill);
		Assert.Equal("Strong hostile, Oleg.", line);

		for (int seed = 0; seed < 10; ++seed) {
			string greeting = text.Pick("GREETINGS", 0, Even, Friendly, new Random(seed), Fill);
			Assert.Contains(greeting, new[] { "Hello, Oleg of Rome.", "Cleopatra greets you." });
		}
	}

	[Fact]
	public void LinesThatCannotBeFilledAreSkipped() {
		DiplomacyText text = Parse(Sample);

		Assert.Null(text.Pick("ASK", 0, Even, Neutral, new Random(1), Fill));
		Assert.Null(text.Pick("MISSING", 0, Even, Neutral, new Random(1), Fill));
		Assert.Equal("What for Gold?", text.Pick("ASK", 0, Even, Neutral, new Random(1),
			(word, role) => word == "GIVE" ? "Gold" : null));
	}

	[Theory]
	[InlineData("AI's name", Role.AIName)]
	[InlineData("AI's leader's name.", Role.AIName)]
	[InlineData("player's name", Role.PlayerName)]
	[InlineData("$player's name", Role.PlayerName)]
	[InlineData("player's civ", Role.PlayerCiv)]
	[InlineData("AI's Civ", Role.AICiv)]
	[InlineData("AI's civ name.", Role.AICiv)]
	[InlineData("AI's people (NOUN)", Role.AIPeople)]
	[InlineData("player's peoples' adjective", Role.PlayerPeople)]
	[InlineData("the AI's enemy", Role.EnemyCiv)]
	[InlineData("AI's enemy's civilization", Role.EnemyCiv)]
	[InlineData("the AI's enemy's people (NOUN)", Role.Other)]
	[InlineData("Civ the player Stabbed", Role.Other)]
	[InlineData("civ the AI wants to embargo", Role.Other)]
	[InlineData("AI civ's best military units.", Role.Other)]
	[InlineData("The AI's city", Role.Other)]
	[InlineData("AI's communications offer", Role.Other)]
	[InlineData("What the AI wants.", Role.Other)]
	public void ThePlaceholderCommentsSayWhoTheyStandFor(string description, Role role) {
		Assert.Equal(role, RoleOf(description));
	}

	[Fact]
	public void APlaceholderWithoutItsNumberIsTheSpeakersCiv() {
		DiplomacyText text = Parse(
			"; $AI0 = AI's name\n#GREET\n#civ 0\n#power 0\n#mood 0\n#random 1\n$AI0 of $CIVNAME greets you, $PLAYER.\n"
			+ "\n#ODD\n#civ 0\n#power 0\n#mood 0\n#random 1\nTake $GIVE.\n");
		static string Words(string word, Role role) => role == Role.AICiv ? "Egypt" : Fill(word, role);

		Assert.Equal("Cleopatra of Egypt greets you, Oleg.", text.Pick("GREET", 0, 0, 0, new Random(0), Words));
		Assert.Null(text.Pick("ODD", 0, 0, 0, new Random(0), Words));
	}
}
