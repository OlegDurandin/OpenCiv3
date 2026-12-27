using System;
using C7.Map;
using Godot;
using C7Engine;
using C7GameData.Save;
using C7Engine.Lua;
using MoonSharp.Interpreter;

/****
	Need to pass values from one scene to another, particularly when loading
	a game in main menu. This script is set to auto load in project settings.
	See https://docs.godotengine.org/en/stable/getting_started/step_by_step/singletons_autoload.html
****/
public partial class GlobalSingleton : Node {
	public GameMode GameMode;
	public Exception StartupError { get; private set; }

	// Will have main menu file picker set this and Game.cs pass it to C7Engine.createGame
	// which then should blank it again to prevent reloading same if going back to main menu
	// and back to game
	public string LoadGamePath;
	// The file at LoadGamePath, already read by the dialog that chose it.
	public SaveGame LoadedSave;
	public bool ContinueCampaign;

	// Generated game data used when starting a new game
	public SaveGame SaveGame;
	public SaveGame PendingScenarioRules;

	// The characteristics of the world to generate. This exists in the singleton
	// to allow the world setup screen to pass the information to the player
	// setup screen, which is what actually kicks off the world generation.
	public WorldCharacteristics WorldCharacteristics;

	public GlobalSingleton() {
		// Resolve the settings file before anything reads or writes settings.
		// We can't rely on the working directory to point at the game.
		C7Settings.SettingsFilePath = GamePaths.SettingsFilePath;

		bool standalone = C7Settings.UseStandaloneMode();
		if (OS.HasFeature("ios")) {
			// A standalone launch saves useStandaloneMode=true. Prefer a new
			// import once, then respect the graphics toggle in the main menu.
			bool available = GamePaths.HasImportedMedia();
			bool seen = C7Settings.GetBoolOrDefault(C7Settings.Locations.SectionName, "ipadMediaFound", false);
			standalone = !available || (seen && standalone);
			C7Settings.SetBool(C7Settings.Locations.SectionName, "ipadMediaFound", available);
		}
		try {
			ActivateGameMode(standalone ? GamePaths.standalone : GamePaths.basic);
		} catch (Exception ex) when (OS.HasFeature("ios")) {
			// LogManager starts after this autoload. Let the menu report the
			// actual error instead of leaving an untyped Godot node behind.
			StartupError = ex;
		}
	}

	public override void _Ready() {
		if (TouchUI.Enabled) GetTree().NodeAdded += TouchUI.Configure;
		Localization.ConnectEngine();
		Localization.ApplyLanguagePreference();
	}

	public void ResetLoadGameFields() {
		PendingScenarioRules = null;
		LoadGamePath = null;
		LoadedSave = null;
		ContinueCampaign = false;
		SaveGame = null;
	}

	public void ActivateGameMode(GameMode.Config config) {
		// Ensure we clear out our image caches, as scenarios and games will
		// use the same filenames but have different content for them.
		Util.ClearCaches();

		GameMode = GameMode.Load(GamePaths.GameModesDir, config);
		EngineStorage.behaviors = GameMode.behaviors;

		LuaTypeRegistrations();

		var (script, textureConfig) = GameMode.textures;
		TextureLoader.SetConfig(script, textureConfig);

		var (audioLua, audioConfig) = GameMode.audio;
		AudioLoader.SetConfig(audioLua, audioConfig);

		C7Settings.SetBool(C7Settings.Locations.SectionName, C7Settings.Locations.UseStandaloneMode,
			config.addonPaths.Contains("standalone"));

		C7Settings.SaveSettings();
	}

	private void LuaTypeRegistrations() {
		// We need to register the "Type" type to be able to inspect
		// the types of C# objects in the Lua code
		UserData.RegisterType<Type>();

		// Note: classes in the C7GameData namespace are already registered as part of GameModeLoader logic
		UserData.RegisterType<CityGraphicsDetails>();
		UserData.RegisterType<PopHead.TextureKey>();
		UserData.RegisterType<LeaderHead.MoodKey>();
		UserData.RegisterType<BorderLayer.TextureDetails>();

		// Note, we register all of AdvisorHeader rather than just
		// AdvisorHead.AdvisorGraphicsDetails because we access the nums
		// in the class as well.
		if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported) {
			_ = Enum.GetValues<AdvisorHead.Advisor>();
			_ = Enum.GetValues<AdvisorHead.Mood>();
			_ = Enum.GetValues<LeaderHead.Mood>();
		}
		UserData.RegisterType<AdvisorHead>();
	}

	public void ToggleStandaloneMode() {
		GameMode.Config newConfig = C7Settings.UseStandaloneMode() ? GamePaths.basic : GamePaths.standalone;

		ActivateGameMode(newConfig);
	}
}
