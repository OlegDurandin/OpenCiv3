using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using C7.UIElements;
using Godot;

/**
 * User preferences: settings that stay stable across games and scenarios, so
 * they are stored in C7.ini rather than in the save file.
 *
 * Deliberately not a PopupOverlay child. Preferences is a main menu style view,
 * not a lightweight in-game modal, so it is a full scene shown and hidden in
 * place, like the advisors.
 */
[GlobalClass]
public partial class Preferences : Control {
	[Export] Civ3Checkbox promptForResearch;
	[Export] Civ3Checkbox advancedUnitButtons;
	[Export] Civ3Checkbox detailedUniqueUnits;

	// TODO: Make an audio volume control scene

	[Export] Civ3HSlider masterVolume;
	[Export] Civ3HSlider musicVolume;
	[Export] Civ3HSlider sfxVolume;
	[Export] Civ3HSlider uiVolume;
	[Export] Civ3HSlider ambienceVolume;
	[Export] Label masterVolumeLabel;
	[Export] Label musicVolumeLabel;
	[Export] Label sfxVolumeLabel;
	[Export] Label uiVolumeLabel;
	[Export] Label ambienceVolumeLabel;
	[Export] Control masterVolumeRow;
	[Export] Control musicVolumeRow;
	[Export] Control sfxVolumeRow;
	[Export] Control uiVolumeRow;
	[Export] Control ambienceVolumeRow;
	[Export] Civ3Checkbox autosaveToggle;
	[Export] LineEdit autosaveCount;
	[Export] Control autosaveRow;
	[Export] OptionButton languageSelector;
	private List<string> languages;
	private Label title;
	public event Action LanguageChanged;
	[Export] Civ3TextureButton close;
	[Export] TextureRect background;

	private AudioManager _audioManager;
	internal event Action<bool> BatterySaverChanged;
	private Label deviceInfo;
	private VBoxContainer moreSwitches;

	public override void _Ready() {
		_audioManager = GlobalAudio.manager;

		// Match the advisor screens: the background texture is set on the
		// TextureRect via textureConfigKey, and the title is drawn with the
		// shared helper so the font and spacing match the other full-screen views.
		title = AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), "PREFERENCES");

		promptForResearch.ButtonPressed = PreferencesSettings.GetPromptForResearch();
		promptForResearch.Toggled += enabled => {
			PreferencesSettings.SetPromptForResearch(enabled);
		};

		advancedUnitButtons.ButtonPressed = PreferencesSettings.GetAdvancedUnitButtons();
		advancedUnitButtons.Toggled += enabled => {
			PreferencesSettings.SetAdvancedUnitButtons(enabled);
		};

		detailedUniqueUnits.Visible = !C7Engine.C7Settings.UseStandaloneMode();
		detailedUniqueUnits.ButtonPressed = PreferencesSettings.GetDetailedUniqueUnits();
		detailedUniqueUnits.Toggled += PreferencesSettings.SetDetailedUniqueUnits;

		SetupSwitches();
		SetupAutosave();
		SetupLanguageSelector();
		if (TouchUI.Enabled) SetupBatterySaver();

		ConnectVolumeSlider(masterVolumeRow, masterVolume, masterVolumeLabel, AudioManager.MasterBus,
			() => { }); // music is always playing (through master)

		ConnectVolumeSlider(musicVolumeRow, musicVolume, musicVolumeLabel, AudioManager.MusicBus,
			() => { }); // music is always playing

		ConnectVolumeSlider(sfxVolumeRow, sfxVolume, sfxVolumeLabel, AudioManager.SfxAudioBus,
			() => _audioManager.PlaySfxAudio("extra.warrior.victory"));

		ConnectVolumeSlider(uiVolumeRow, uiVolume, uiVolumeLabel, AudioManager.UIAudioBus,
			() => _audioManager.PlayUIAudio("buttons.button_1"));

		ConnectVolumeSlider(ambienceVolumeRow, ambienceVolume, ambienceVolumeLabel, AudioManager.AmbienceAudioBus,
			() => _audioManager.PlayAmbienceAudio("ambience.oriole"));

		TextureLoader.SetButtonTextures(close, "ui.exit");
		close.Pressed += HidePreferences;
	}

	// The rest of Civ3's switches, in the free columns.
	private void SetupSwitches() {
		VBoxContainer Column() {
			var column = new VBoxContainer { MouseFilter = MouseFilterEnum.Pass };
			column.AddThemeConstantOverride("separation", TouchUI.Enabled ? 0 : 8);
			promptForResearch.GetParent().GetParent().AddChild(column);
			return column;
		}
		var game = Column();
		// The unit switches that would push the volumes off a small screen.
		moreSwitches = Column();
		void Add(Control parent, string text, PreferencesSettings.Switch setting) {
			var toggle = new Civ3Checkbox { Text = text, FontSize = 11 };
			parent.AddChild(toggle);
			toggle.CustomMinimumSize = new Vector2(260, TouchUI.Enabled ? 40 : 18);
			toggle.ButtonPressed = setting.Value;
			toggle.Toggled += on => setting.Value = on;
		}
		Add(game, "Always wait at end of turn", PreferencesSettings.WaitAtEndOfTurn);
		Add(game, "Show wonder initiation messages", PreferencesSettings.WonderStarts);
		Add(game, "Warn about civil disorder", PreferencesSettings.DisorderWarnings);
		Add(game, "Always renegotiate deals", PreferencesSettings.RenegotiateDeals);
		// The names are too long for three columns.
		var units = advancedUnitButtons.GetParent<GridContainer>();
		units.Columns = 2;
		units.AddThemeConstantOverride("h_separation", 60);
		if (TouchUI.Enabled) {
			units.AddThemeConstantOverride("v_separation", 0);
			advancedUnitButtons.CustomMinimumSize = detailedUniqueUnits.CustomMinimumSize = new Vector2(212, 40);
			foreach (var row in new[] { masterVolumeRow, musicVolumeRow, sfxVolumeRow, uiVolumeRow, ambienceVolumeRow })
				row.CustomMinimumSize = new Vector2(0, 34);
			languageSelector.CustomMinimumSize = new Vector2(160, 44);
		}
		Add(units, "Keep building the same units", PreferencesSettings.RepeatUnits);
		Add(units, "Animate battles", PreferencesSettings.AnimateBattles);
		Add(units, "Animate our moves", PreferencesSettings.AnimateMoves);
		Add(units, "Animate our automated moves", PreferencesSettings.AnimateAutomated);
		Add(units, "Animate moves of friends", PreferencesSettings.AnimateFriends);
		Add(units, "Animate moves of enemies", PreferencesSettings.AnimateEnemies);
		Add(moreSwitches, "Show team color discs", PreferencesSettings.TeamDiscs);
		Add(moreSwitches, "Stop automation near friends", PreferencesSettings.StopAutomationForFriends);
		Add(moreSwitches, "Stop automation near enemies", PreferencesSettings.StopAutomationForEnemies);
	}

	private void SetupBatterySaver() {
		var toggle = new Civ3Checkbox {
			Name = "BatterySaver",
			Text = "Battery saver (30 FPS)",
		};
		var grid = promptForResearch.GetParent().GetParent();
		moreSwitches.AddChild(toggle);
		toggle.CustomMinimumSize = new Vector2(260, 44);
		toggle.ButtonPressed = PreferencesSettings.GetBatterySaver();
		toggle.Toggled += enabled => {
			PreferencesSettings.SetBatterySaver(enabled);
			BatterySaverChanged?.Invoke(enabled);
		};
		deviceInfo = new Label { Name = "DeviceInfo", VerticalAlignment = VerticalAlignment.Center };
		deviceInfo.AddThemeFontSizeOverride("font_size", 14);
		deviceInfo.AddThemeColorOverride("font_color", new Color("36280f"));
		grid.AddChild(deviceInfo);
		VisibilityChanged += RefreshDeviceInfo;
		RefreshDeviceInfo();
	}

	private unsafe void RefreshDeviceInfo() {
		if (!IsVisibleInTree()) return;
		var lines = new List<string>();
		var handle = NativeLibrary.GetMainProgramHandle();
		if (NativeLibrary.TryGetExport(handle, "OpenCiv3Battery", out var battery)) {
			int start, minutes;
			int level = ((delegate* unmanaged[Cdecl]<int*, int*, int>)battery)(&start, &minutes);
			if (level >= 0)
				lines.Add(start >= 0 && minutes > 0
					? Localization.TrFormat("Battery {0}% → {1}% in {2} min", start, level, minutes)
					: Localization.TrFormat("Battery {0}%", level));
		}
		if (NativeLibrary.TryGetExport(handle, "OpenCiv3ProfileExpiry", out var expiry)) {
			long seconds = ((delegate* unmanaged[Cdecl]<long>)expiry)();
			if (seconds > 0) {
				var date = DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime();
				lines.Add(Localization.TrFormat("Signed until {0}", date.ToString("dd.MM.yyyy HH:mm")));
				lines.Add(Localization.TrFormat("{0} h remaining", Math.Max(0, (int)(date - DateTimeOffset.Now).TotalHours)));
			}
		}
		deviceInfo.Text = string.Join("\n", lines);
	}

	private void SetupAutosave() {
		if (autosaveRow == null) {
			return;
		}
		if (autosaveToggle == null || autosaveCount == null) {
			autosaveRow.Visible = false;
			return;
		}

		int autosaveTurns = PreferencesSettings.GetAutosaveTurns();
		bool autoSavesEnabled = autosaveTurns > 0;

		autosaveToggle.SetPressedNoSignal(autoSavesEnabled);
		SetAutosaveToggleLabel(autoSavesEnabled);
		autosaveToggle.UpdateVisuals();

		autosaveCount.Visible = autoSavesEnabled;
		autosaveCount.Text = autosaveTurns.ToString();

		autosaveToggle.Toggled += enabled => {
			int value = enabled && int.TryParse(autosaveCount.Text, out int parsed) && parsed > 0
				? parsed
				: PreferencesSettings.DefaultAutosaveTurns;
			autosaveCount.Visible = enabled;
			SetAutosaveToggleLabel(enabled);
			ApplyAutosaveCount(enabled ? value : 0);
		};

		autosaveCount.TextSubmitted += _ => ApplyAutosaveCountFromText();
		autosaveCount.FocusExited += ApplyAutosaveCountFromText;
	}

	private void SetupLanguageSelector() {
		if (languageSelector == null) {
			return;
		}

		StyleBoxFlat styleBox = new() {
			BorderColor = Color.Color8(150, 150, 150, 220),
			BgColor = Color.Color8(255, 255, 255, 0),
			BorderWidthBottom = 2,
			BorderWidthLeft = 2,
			BorderWidthRight = 2,
			BorderWidthTop = 2,
			ContentMarginLeft = 4,
			ContentMarginRight = 4,
		};
		languageSelector.AddThemeStyleboxOverride("normal", styleBox);
		languageSelector.AddThemeStyleboxOverride("hover", styleBox);
		languageSelector.AddThemeStyleboxOverride("pressed", styleBox);
		languageSelector.GetPopup().SetTransparentBackground(false);

		// The first item follows the OS language. It is left to the OptionButton
		// to translate, so that it follows a language change right away. The
		// others are listed by their own names, as language pickers usually do.
		languages = [Localization.SystemLanguage, .. Localization.AvailableLanguages()];
		string current = PreferencesSettings.GetLanguage();
		for (int i = 0; i < languages.Count; i++) {
			string language = languages[i];
			languageSelector.AddItem(language == Localization.SystemLanguage
				? "System language"
				: Localization.LanguageName(language));
			if (language == current) {
				languageSelector.Select(i);
			}
		}

		languageSelector.ItemSelected += index => ChooseLanguage(languages[(int)index]);
	}

	public void ChooseLanguage(string language) {
		if (PreferencesSettings.GetLanguage() == language) return;
		PreferencesSettings.SetLanguage(language);
		Localization.ApplyLanguagePreference();
		languageSelector?.Select(languages.IndexOf(language));
		// The title is measured and positioned for the translated text.
		title.QueueFree();
		title = AdvisorUtils.CreateAdvisorTitle(background, background.Texture.GetWidth(), "PREFERENCES");
		LanguageChanged?.Invoke();
	}

	private void SetAutosaveToggleLabel(bool enabled) {
		autosaveToggle.Text = enabled ? "Enable autosaving    #Saves to keep: " : "Enable autosaving";
	}

	private void ApplyAutosaveCountFromText() {
		int value = int.TryParse(autosaveCount.Text, out int parsed)
			? parsed
			: PreferencesSettings.DefaultAutosaveTurns;
		ApplyAutosaveCount(value);
	}

	private void ApplyAutosaveCount(int value) {
		int clamped = Math.Clamp(value, PreferencesSettings.MinAutosaveTurns, PreferencesSettings.MaxAutosaveTurns);
		PreferencesSettings.SetAutosaveTurns(clamped);
		autosaveCount.Text = clamped.ToString();
		autosaveToggle.SetPressedNoSignal(clamped > 0);
	}

	private void ConnectVolumeSlider(Control row, Civ3HSlider slider, Label valueLabel, string bus,
		Action callback) {
		int volume = _audioManager.GetBusVolume(bus);
		if (volume < 0) {
			row.Visible = false;
			return;
		}

		slider.Value = volume;
		UpdateVolumeLabel(valueLabel, volume);

		slider.ValueChanged += value => {
			UpdateVolumeLabel(valueLabel, (int)value);
			_audioManager.SetBusVolumePercent(bus, (int)value);
		};
		slider.DragEnded += changed => {
			_audioManager.SetBusVolume(bus, (int)slider.Value);
			callback?.Invoke();
		};
	}

	private static void UpdateVolumeLabel(Label label, int volume) {
		label.Text = volume == 0 ? "Off" : $"{volume}%";
	}

	public void ShowPreferences() {
		Show();
	}

	public void HidePreferences() {
		Hide();
	}
}
