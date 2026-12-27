using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using C7Engine;
using C7GameData.Save;
using QueryCiv3;
using Xunit;

namespace EngineTests.Utils;

public class RemoteSaveLoader {
	protected static readonly string C7GameDataTestsFolderName = "EngineTests";
	private static string getDataPath(string file) => Path.Combine(testDirectory, "data", file);
	private static string defaultBicPath => Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "conquests.biq");
	private static string defaultPediaIconsPath => Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Text", "PediaIcons.txt");
	private static string defaultCivilopediaTextPath => Path.Combine(Civ3Location.GetCiv3Path(), "Conquests", "Text", "Civilopedia.txt");

	private static string testDirectory {
		get {
			string[] parts = AppDomain.CurrentDomain.BaseDirectory.Split(Path.DirectorySeparatorChar);
			int pos = parts.Reverse().ToList().FindIndex(s => s == C7GameDataTestsFolderName);
			string up = string.Concat("..", Path.DirectorySeparatorChar);
			string relativePath = string.Concat(Enumerable.Repeat(up, pos - 1));
			return Path.GetFullPath(relativePath);
		}
	}

	protected static async Task<(SaveGame game, Exception ex, string savePath)> LoadGameAndData(string saveName, string savesFolder, string uri, string biqPath = "default", string pediaPath = "default") {
		// OC3_TEST_DATA points at an existing EngineTests/data directory.
		// Use its fixtures read-only, including from a second worktree.
		string local = Environment.GetEnvironmentVariable("OC3_TEST_DATA");
		bool offline = !string.IsNullOrWhiteSpace(local);
		string savesPath = offline ? Path.Combine(local, savesFolder) : getDataPath(savesFolder);
		string savePath = Path.Combine(savesPath, saveName);
		if (offline) {
			if (!File.Exists(savePath))
				throw new FileNotFoundException("Missing local test save under OC3_TEST_DATA", savePath);
		} else {
			Directory.CreateDirectory(savesPath);
			if (uri.Contains("dropbox") && uri.EndsWith("&dl=0"))
				throw new Exception("Use dl=1 for a direct save download.");
			using HttpClient client = new();
			await File.WriteAllBytesAsync(savePath, await client.GetByteArrayAsync(uri));
		}

		SaveGame game = null;
		Exception ex = Record.Exception(() => {
			game = SaveManager.LoadSave(Path.GetFullPath(savePath), biqPath == "default" ? defaultBicPath : biqPath,
				(relativeModePath) => { return pediaPath == "default" ? defaultPediaIconsPath : pediaPath; },
				(relativeModePath) => { return defaultCivilopediaTextPath; });
		});

		return (game, ex, savePath);
	}
}
