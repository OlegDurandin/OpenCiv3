
using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using Godot;
using Serilog;

[GlobalClass]
public partial class AudioManager : Node {
	private ILogger log;

	[Export] AudioStreamPlayer musicPlayer;
	[Export] AudioStreamPlayer sfxAudioPlayer;
	[Export] AudioStreamPlayer uiAudioPlayer;
	[Export] AudioStreamPlayer ambienceAudioPlayer;

	private PolyphonicAudioPlayer _polyMusicPlayer;
	private PolyphonicAudioPlayer _polySfxAudioPlayer;
	private PolyphonicAudioPlayer _polyUiAudioPlayer;
	private PolyphonicAudioPlayer _polyAmbienceAudioPlayer;

	public static string MasterBus = "Master";
	public static string MusicBus = "Music";
	public static string SfxAudioBus = "Sfx";
	public static string UIAudioBus = "UI";
	public static string AmbienceAudioBus = "Ambience";

	private bool masterEnabled = true;
	private bool musicEnabled = true;
	private bool sfxAudioEnabled = true;
	private bool uiAudioEnabled = true;
	private bool ambienceAudioEnabled = true;

	// Maps a bus to the settings key holding its volume. Public so settings UI
	// can drive a bus without repeating the magic strings.
	public static readonly Dictionary<string, string> BusVolumeKeys = new() {
		{ MasterBus, C7Settings.Audio.MasterVolume },
		{ MusicBus, C7Settings.Audio.MusicVolume },
		{ SfxAudioBus, C7Settings.Audio.SfxAudioVolume },
		{ UIAudioBus, C7Settings.Audio.UiAudioVolume },
		{ AmbienceAudioBus, C7Settings.Audio.AmbienceAudioVolume },
	};

	public override void _Ready() {
		log = LogManager.ForContext<AudioManager>();

		masterEnabled = ConfigureVolume(C7Settings.Audio.MasterVolume, MasterBus);

		musicEnabled = ConfigureVolume(C7Settings.Audio.MusicVolume, MusicBus);
		_polyMusicPlayer = new PolyphonicAudioPlayer(musicPlayer, 2);

		sfxAudioEnabled = ConfigureVolume(C7Settings.Audio.SfxAudioVolume, SfxAudioBus);
		_polySfxAudioPlayer = new PolyphonicAudioPlayer(sfxAudioPlayer, 32);

		uiAudioEnabled = ConfigureVolume(C7Settings.Audio.UiAudioVolume, UIAudioBus);
		_polyUiAudioPlayer = new PolyphonicAudioPlayer(uiAudioPlayer, 8);

		ambienceAudioEnabled = ConfigureVolume(C7Settings.Audio.AmbienceAudioVolume, AmbienceAudioBus);
		_polyAmbienceAudioPlayer = new PolyphonicAudioPlayer(ambienceAudioPlayer, 8);
	}

	private bool ConfigureVolume(string volumeKey, string audioBus) {
		try {
			// A missing key means the user never set it: fall back to full volume
			string volume = C7Settings.GetSettingsValueOrDefault(C7Settings.Audio.SectionName, volumeKey, "100");
			float volumeDb = LogicalVolumeAsDecibel(int.Parse(volume));

			if (volumeDb == float.MinValue) {
				return false;
			}

			log.Debug("setting {volumeKey} to {volume}, which is {offset} decibel (offset)",
				volumeKey, volume, volumeDb);

			int busIndex = AudioServer.GetBusIndex(audioBus);
			AudioServer.SetBusVolumeDb(busIndex, volumeDb);

			return true;
		} catch (ApplicationException ex) {
			log.Error(ex, "could not configure {volumeKey}", volumeKey);
			return false;
		}
	}

	/**
	 * Godot uses a decibel offset volume system, described at https://docs.godotengine.org/en/stable/tutorials/audio/audio_buses.html
	 * This is what audio professionals would use, but is not intuitive to end users.
	 * In this system, a 6db difference halves or doubles the volume.
	 * Our users are probably more used to a 0% to 100% system.
	 * So this method converts between them.
	 */
	public static float LogicalVolumeAsDecibel(int volume) {
		if (volume <= 0) {
			return float.MinValue;
		}
		if (volume >= 100) {
			return 0;
		}
		return 20.0f * (float)(Math.Log10(volume / 100.0f));
	}

	// TODO: mixing, transitions
	// See: https://www.youtube.com/watch?app=desktop&v=07Kyqqg31FI&t=346s

	/*
	 * Audio buses - general methods for managing audio buses
	 */

	/// <summary>
	/// The user's volume for a bus, as a 0-100 percentage, or -1 if the bus is
	/// unknown.
	/// </summary>
	public int GetBusVolume(string bus) {
		if (!BusVolumeKeys.TryGetValue(bus, out string key)) {
			log.Warning("No volume setting known for bus {bus}", bus);
			return -1;
		}
		string stored = C7Settings.GetSettingsValueOrDefault(C7Settings.Audio.SectionName, key, "100");
		return int.TryParse(stored, out int volume) ? volume : 100;
	}

	public void SetBusVolume(string bus, int volume) {
		if (!BusVolumeKeys.TryGetValue(bus, out string key)) {
			log.Warning("No volume setting known for bus {bus}", bus);
			return;
		}
		volume = Mathf.Clamp(volume, 0, 100);
		C7Settings.SetValue(C7Settings.Audio.SectionName, key, volume.ToString());
		C7Settings.SaveSettings();
		SetBusVolumeDb(bus, LogicalVolumeAsDecibel(volume));
	}

	public void SetBusVolumePercent(string bus, int volume) {
		SetBusVolumeDb(bus, LogicalVolumeAsDecibel(Mathf.Clamp(volume, 0, 100)));
	}

	private void SetBusVolumeDb(string bus, float volumeDb) {
		int busIndex = AudioServer.GetBusIndex(bus);
		if (busIndex < 0) {
			log.Warning("Audio bus {bus} not found", bus);
			return;
		}
		AudioServer.SetBusVolumeDb(busIndex, volumeDb);
		AudioServer.SetBusMute(busIndex, volumeDb == float.MinValue);
	}


	/*
	 * Music - only one track playing at any one point
	 */

	private long currentMusicId = AudioStreamPlaybackPolyphonic.InvalidId;

	public void PlayMusic(string configKey) {
		AudioStream stream = AudioLoader.Load(configKey);

		if (stream == null)
			return;

		requestedTracks = [];
		playlist = [];
		if (currentMusicId != AudioStreamPlaybackPolyphonic.InvalidId) {
			_polyMusicPlayer.Stop(currentMusicId);
			currentMusicId = AudioStreamPlaybackPolyphonic.InvalidId;
		}

		currentMusicId = _polyMusicPlayer.Play(stream);
	}

	// The tracks of a game, played one after another, over and over.
	private List<string> playlist = [];
	private List<string> requestedTracks = [];
	private int nextTrack;

	private static readonly string[] EraMusic = ["ancient", "middle", "industrial", "modern"];

	/// Plays the music of an era, starting with the player's own culture.
	/// Does nothing if it is already playing.
	public void PlayEraMusic(int eraIndex, string cultureGroup) {
		var tracks = AudioLoader.ListPaths("music." + EraMusic[Math.Clamp(eraIndex, 0, EraMusic.Length - 1)]);
		// OrderBy keeps the order of the others.
		List<string> wanted = tracks.OrderBy(t => t.name == cultureGroup ? 0 : 1).Select(t => t.path).ToList();
		PlayAll(wanted);
	}

	private void PlayAll(List<string> tracks) {
		if (tracks.Count > 0 && tracks.SequenceEqual(requestedTracks))
			return;

		StopMusic();
		// Keep the original request separate so missing files don't restart a track every turn.
		requestedTracks = tracks;
		playlist = new List<string>(tracks);
		nextTrack = 0;
		PlayNextTrack();
	}

	/// Plays what the scenario lists in its Text/music.txt, one file a line
	/// under Sounds/Build. False if it has no such list.
	public bool PlayScenarioMusic() {
		var tracks = Util.ScenarioLines("Text/music.txt").Select(line => "Sounds/Build/" + line.Replace('\\', '/')).ToList();
		tracks.RemoveAll(path => System.IO.Path.GetExtension(path).ToLowerInvariant() is not (".mp3" or ".ogg" or ".oga" or ".wav"));
		if (tracks.Count == 0) return false;
		PlayAll(tracks);
		return playlist.Count > 0;
	}

	/// The music of a talk, by the other leader's culture, the time (up to the
	/// middle ages, or later) and whether there is war.
	public void PlayDiplomacyMusic(int eraIndex, string cultureGroup, bool war) {
		if (C7Settings.UseStandaloneMode()) return;
		string mood = (eraIndex < 2 ? "early_" : "late_") + (war ? "war" : "peace");
		var track = AudioLoader.ListPaths("diplomacy." + cultureGroup).Where(t => t.name == mood).Select(t => t.path).ToList();
		if (track.Count > 0) PlayAll(track);
	}

	public override void _Process(double delta) {
		if (playlist.Count > 0 && !_polyMusicPlayer.IsPlaying(currentMusicId))
			PlayNextTrack();
	}

	private void PlayNextTrack() {
		// Drop the tracks this installation doesn't have.
		while (playlist.Count > 0) {
			nextTrack %= playlist.Count;
			AudioStream stream = AudioLoader.LoadFromPath(playlist[nextTrack]);
			if (stream != null) {
				if (stream is AudioStreamMP3 mp3) mp3.Loop = false;
				if (stream is AudioStreamOggVorbis ogg) ogg.Loop = false;
				currentMusicId = _polyMusicPlayer.Play(stream);
				if (currentMusicId == AudioStreamPlaybackPolyphonic.InvalidId)
					playlist = [];
				nextTrack++;
				return;
			}
			log.Warning("Music track {track} not found", playlist[nextTrack]);
			playlist.RemoveAt(nextTrack);
		}
	}

	public void StopMusic() {
		requestedTracks = [];
		playlist = [];
		if (currentMusicId != AudioStreamPlaybackPolyphonic.InvalidId) {
			_polyMusicPlayer.Stop(currentMusicId);
			currentMusicId = AudioStreamPlaybackPolyphonic.InvalidId;
		}
	}

	/*
	 * Separate channels for SFX, UI, and Ambient sounds.
	 * Each one is polyphonic, able to play overlapping tracks.
	 */

	private Dictionary<string, AudioStream> audioCache = new ();

	public void PlaySfxAudioByPath(string audioPath) {
		if (!audioCache.TryGetValue(audioPath, out AudioStream stream)) {
			stream = AudioLoader.LoadFromPath(audioPath);
			audioCache.Add(audioPath, stream);
		}
		if (stream != null)
			_polySfxAudioPlayer.Play(stream);
	}

	public void PlaySfxAudio(string configKey) {
		var stream = AudioLoader.Load(configKey);
		if (stream != null)
			_polySfxAudioPlayer.Play(stream);
	}

	public void PlayUIAudio(string configKey) {
		var stream = AudioLoader.Load(configKey);
		if (stream != null)
			_polyUiAudioPlayer.Play(stream);
	}

	public void PlayAmbienceAudio(string configKey) {
		var stream = AudioLoader.Load(configKey);
		if (stream != null)
			_polyAmbienceAudioPlayer.Play(stream);
	}
}
