using System.IO;
using System.Linq;
using C7Engine;
using C7GameData.Save;
using Xunit;

namespace EngineTests;

public class AutosaveTest {
	private static void WriteCheckpoint(string path, int turn) {
		new SaveGame {
			TurnNumber = turn,
			Map = new SaveMap { tilesWide = 2, tilesTall = 1, tiles = [new SaveTile { baseTerrain = "grassland" }] },
			Players = [new SavePlayer { human = true }]
		}.Save(path, streamForIos: true);
	}

	[Fact]
	public void ContinueRecoversInTheSameCampaignWithoutOverwritingBrokenFiles() {
		var root = Directory.CreateTempSubdirectory();
		try {
			string folder = root.CreateSubdirectory("C7-one").FullName;
			string older = Path.Combine(folder, Path.GetFileName(AutosaveName(40)));
			string latest = Path.Combine(folder, Path.GetFileName(AutosaveName(41)));
			string resume = Path.Combine(folder, "Resume.json");
			WriteCheckpoint(older, 40);
			File.WriteAllText(latest, "{}");
			File.WriteAllText(resume, "{\"map\":");
			WriteCheckpoint(Path.Combine(folder, "manual.json"), 92);
			WriteCheckpoint(Path.Combine(root.CreateSubdirectory("C7-other").FullName, "Resume.json"), 55);
			var restored = Autosave.ReadForContinue(root.FullName, resume);
			Assert.Equal(older, restored.Path);
			Assert.Equal(40, restored.Save.TurnNumber);
			Assert.Equal("{\"map\":", File.ReadAllText(resume));
			File.Delete(older);
			Assert.Throws<InvalidDataException>(() => Autosave.ReadForContinue(root.FullName, resume));
		} finally {
			root.Delete(true);
		}
	}

	[Fact]
	public void ContinuePrefersResumeOnTieAndCanRecoverIfItDisappears() {
		var root = Directory.CreateTempSubdirectory();
		try {
			string folder = root.CreateSubdirectory("C7-test").FullName;
			string start = Path.Combine(folder, Path.GetFileName(AutosaveName(15)));
			string resume = Path.Combine(folder, "Resume.json");
			WriteCheckpoint(resume, 15);
			WriteCheckpoint(start, 15);
			File.SetLastWriteTimeUtc(start, File.GetLastWriteTimeUtc(resume));
			Assert.Equal(resume, Autosave.LatestCheckpoint(root.FullName));
			Assert.Equal(resume, Autosave.ReadForContinue(root.FullName, resume).Path);
			File.Delete(resume);
			Assert.Equal(start, Autosave.ReadForContinue(root.FullName, resume).Path);
			WriteCheckpoint(Path.Combine(root.FullName, Path.GetFileName(AutosaveName(16))), 16);
			string legacy = Path.Combine(root.FullName, "Resume.json");
			File.WriteAllText(legacy, "null");
			Assert.Throws<InvalidDataException>(() => Autosave.ReadForContinue(root.FullName, legacy));
		} finally {
			root.Delete(true);
		}
	}

	[Fact]
	public void ResumeFindsLatestCampaignAndKeepsLegacyAndOlderTurns() {
		var root = Directory.CreateTempSubdirectory();
		try {
			Assert.Null(Autosave.LatestCheckpoint(root.FullName));
			string legacy = Path.Combine(root.FullName, Path.GetFileName(AutosaveName(0)));
			File.WriteAllText(legacy, "{}");
			File.SetLastWriteTimeUtc(legacy, System.DateTime.UtcNow.AddDays(-2));
			Assert.Equal(legacy, Autosave.LatestCheckpoint(root.FullName));
			string first = Autosave.CampaignFolder(root.FullName, legacy, null);
			string second = Autosave.CampaignFolder(root.FullName, null, null);
			Assert.NotEqual(first, second);
			Directory.CreateDirectory(first);
			Directory.CreateDirectory(second);
			string turn = Path.Combine(first, Path.GetFileName(AutosaveName(2)));
			File.WriteAllText(turn, "{}");
			File.SetLastWriteTimeUtc(turn, System.DateTime.UtcNow.AddDays(-1));
			string resume = Path.Combine(first, "Resume.json");
			File.WriteAllText(resume, "{}");
			File.WriteAllText(Path.Combine(second, "Resume.json.tmp"), "");
			Assert.Equal(resume, Autosave.LatestCheckpoint(root.FullName));
			Assert.Equal(first, Autosave.CampaignFolder(root.FullName, resume, null));
			Assert.NotEqual(first, Autosave.CampaignFolder(root.FullName, turn, null));
			Assert.DoesNotContain(resume, Autosave.SelectFilesToPrune([turn, resume], 0));
			Assert.True(File.Exists(legacy));
		} finally {
			root.Delete(true);
		}
	}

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
