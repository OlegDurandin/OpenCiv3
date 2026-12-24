using System.IO;
using System.Linq;
using C7Engine;
using C7GameData.Save;
using Xunit;

namespace EngineTests;

public class AutosaveTest {
	[Fact]
	public void StartingOrRewindingACampaignCannotPruneAnotherGame() {
		var root = Directory.CreateTempSubdirectory();
		try {
			string WriteTurn(string folder, int number) {
				Directory.CreateDirectory(folder);
				string path = Path.Combine(folder, Path.GetFileName(AutosaveName(number)));
				File.WriteAllText(path, "{}");
				return path;
			}

			string legacy = WriteTurn(root.FullName, 0);
			string first = Autosave.CampaignFolder(root.FullName, null, null);
			string initial = WriteTurn(first, 0);
			string previous = WriteTurn(first, 1);
			string latest = WriteTurn(first, 2);
			Assert.Equal(first, Autosave.CampaignFolder(root.FullName, latest, null));
			Assert.NotEqual(first, Autosave.CampaignFolder(root.FullName, previous, null));
			Assert.NotEqual(root.FullName, Autosave.CampaignFolder(root.FullName, legacy, null));

			string second = Autosave.CampaignFolder(root.FullName, null, null);
			Assert.NotEqual(first, second);
			string other = WriteTurn(second, 1);
			Autosave.Prune(first, 1);
			Assert.False(File.Exists(previous));
			Assert.True(File.Exists(initial));
			Assert.True(File.Exists(latest));
			Assert.True(File.Exists(other));
			Assert.True(File.Exists(legacy));
		} finally {
			root.Delete(true);
		}
	}

	[Fact]
	public void ReplacingSaveLeavesOneReadableFile() {
		var root = Directory.CreateTempSubdirectory();
		try {
			string path = Path.Combine(root.FullName, "turn.json");
			new SaveGame { Seed = 1 }.Save(path);
			new SaveGame { Seed = 2 }.Save(path);
			Assert.Equal(2, SaveGame.LoadFromJSON(File.ReadAllText(path)).Seed);
			Assert.Single(root.GetFiles());
		} finally {
			root.Delete(true);
		}
	}

	private static string AutosaveName(int turn) {
		return Path.Combine("saves", "Auto", $"Bismark of the Germans-Turn {turn:000}-4000 BC.json");
	}

	[Fact]
	public void KeepsTurnZeroAndMostRecentTurns() {
		string[] files = [AutosaveName(0), AutosaveName(1), AutosaveName(2), AutosaveName(3), AutosaveName(4)];

		string[] pruned = Autosave.SelectFilesToPrune(files, 2).OrderBy(path => path).ToArray();

		Assert.Equal(new[] { files[1], files[2] }, pruned);
	}

	[Fact]
	public void ZeroTurnsKeepsOnlyTurnZero() {
		string[] files = [AutosaveName(0), AutosaveName(1), AutosaveName(2)];

		string[] pruned = Autosave.SelectFilesToPrune(files, 0).OrderBy(path => path).ToArray();

		Assert.Equal(new[] { files[1], files[2] }, pruned);
	}

	[Fact]
	public void IgnoresFilesWithoutATurnNumber() {
		string[] files = [AutosaveName(0), AutosaveName(1), Path.Combine("saves", "manual-save.json")];

		string[] pruned = Autosave.SelectFilesToPrune(files, 0).ToArray();

		Assert.Equal(new[] { files[1] }, pruned);
	}
}
