using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Action = C7GameData.MapUnit.AnimatedAction;
using C7GameData;
using Godot;

namespace C7.Map;

// A unit can have a still, directional clips, or both. Missing actions use the standard media.
internal sealed partial class UniqueUnitSprites {
	[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
	[JsonSerializable(typeof(Dictionary<string, Entry>))]
	private partial class SpriteJsonContext : JsonSerializerContext { }

	private sealed record Sequence(string Name, Vector2[] Offsets, float LeftEdge);
	private enum Projectile { None, Arrow, Javelin, Stone }

	private sealed record Clip(string Folder, int Frames, int AnchorX, int AnchorY) {
		public float Lunge { get; init; }
		public Projectile Shot { get; init; }
		public float ShotHeight { get; init; } = 31;
		public float? ShotReach { get; init; }
		public bool SingleStride { get; init; }
		public readonly Dictionary<TileDirection, Sequence> Sequences = new();
	}

	private sealed record Entry(string Sheet, int X, int Y, int Width, int Height, int Size) {
		public int PixelsPerMapPixel { get; init; }
		public Dictionary<Action, Clip> Animations { get; init; }
		public string AnimationName;
	}

	private static string DirectoryPath => Path.Combine(GamePaths.GameModesDir, "civ3", "unit-sprites");
	private Dictionary<string, Entry> entries;
	private readonly Dictionary<string, Image> sheets = new();

	private static Dictionary<string, Entry> ReadManifest() {
		try {
			string json = File.ReadAllText(Path.Combine(DirectoryPath, "units.json"));
			return JsonSerializer.Deserialize<Dictionary<string, Entry>>(json, new JsonSerializerOptions {
				TypeInfoResolver = SpriteJsonContext.Default,
				Converters = { new JsonStringEnumConverter<Action>(), new JsonStringEnumConverter<Projectile>() }
			}) ?? new();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
			GD.PushWarning($"Cannot load unique unit sprites: {ex.Message}");
			return new();
		}
	}

	private Image LoadSheet(string name) {
		if (!sheets.TryGetValue(name, out Image sheet)) {
			sheet = new Image();
			if (sheet.Load(Path.Combine(DirectoryPath, name)) != Error.Ok) {
				GD.PushWarning($"Cannot load {name}. Using regular unit animations.");
				sheet.Dispose();
				sheet = null;
			}
			sheets[name] = sheet;
		}
		return sheet;
	}

	private static void AddFrame(SpriteFrames frames, string name, Image image) {
		image.FixAlphaEdges();
		image.GenerateMipmaps();
		frames.AddFrame(name, ImageTexture.CreateFromImage(image));
	}

	private bool RegisterStill(SpriteFrames frames, string key, Entry entry) {
		Image sheet = LoadSheet(entry.Sheet);
		Rect2I rect = new(entry.X, entry.Y, entry.Width, entry.Height);
		if (sheet == null || !rect.HasArea() || entry.Size <= 0 || !new Rect2I(Vector2I.Zero, sheet.GetSize()).Encloses(rect)) {
			return false;
		}

		using Image image = sheet.GetRegion(rect);
		image.Convert(Image.Format.Rgba8);
		entry.AnimationName = "unique_" + key;
		frames.AddAnimation(entry.AnimationName);
		AddFrame(frames, entry.AnimationName, image);
		return true;
	}

	// Load only the requested direction. Keep the occupied pixels on the GPU
	// and store their offsets from a common ground point to prevent jitter.
	private static Sequence RegisterSequence(SpriteFrames frames, string key, Action action, TileDirection direction, Clip clip) {
		using Image sheet = new();
		if (clip.Frames <= 0 || string.IsNullOrEmpty(clip.Folder) ||
				sheet.Load(Path.Combine(DirectoryPath, clip.Folder, direction + ".webp")) != Error.Ok ||
				sheet.GetWidth() % clip.Frames != 0) {
			GD.PushWarning($"Cannot load {key} {action} {direction}. Using regular unit graphics.");
			return null;
		}
		sheet.Convert(Image.Format.Rgba8);
		Vector2I size = new(sheet.GetWidth() / clip.Frames, sheet.GetHeight());
		Vector2 anchor = new(clip.AnchorX, clip.AnchorY);
		string name = $"unique_{key}_{action}_{direction}";
		Vector2[] offsets = new Vector2[clip.Frames];
		float leftEdge = 0;
		frames.AddAnimation(name);
		for (int col = 0; col < clip.Frames; col++) {
			using Image frame = sheet.GetRegion(new Rect2I(new Vector2I(col * size.X, 0), size));
			Rect2I bounds = frame.GetUsedRect().Grow(2).Intersection(new Rect2I(Vector2I.Zero, size));
			using Image cropped = frame.GetRegion(bounds);
			leftEdge = Math.Min(leftEdge, bounds.Position.X - anchor.X);
			offsets[col] = (Vector2)bounds.Position + (Vector2)bounds.Size * 0.5f - anchor;
			AddFrame(frames, name, cropped);
		}
		return new Sequence(name, offsets, leftEdge);
	}

	private static void DrawShadow(LooseView view, Vector2 ground, float width, Color color) {
		float radius = Math.Clamp(width * 0.42f, 11, 25);
		view.DrawSetTransform(ground, 0, new Vector2(1, 0.32f));
		view.DrawCircle(Vector2.Zero, radius, new Color(0, 0, 0, 0.25f), true, -1, true);
		view.DrawArc(Vector2.Zero, radius, 0.4f, Mathf.Pi - 0.4f, 24, color, 1.6f, true);
		view.DrawSetTransform(Vector2.Zero);
	}

	// The approach peaks around the attack frame. Only the rendered pose
	// moves between tiles, so the attacker keeps its position on the map.
	private static Vector2 LungeOffset(MapUnit.Appearance appearance, float lunge) {
		(int dx, int dy) = appearance.direction.ToCoordDiff();
		// The same weapon covers a larger fraction of a short diagonal step.
		float distance = dx == 0 || dy == 0 ? lunge : Math.Max(0, 1 - (1 - lunge) * 1.37f);
		float advance = Mathf.SmoothStep(0, 0.46f, appearance.progress);
		float retreat = Mathf.SmoothStep(0.57f, 1, appearance.progress);
		return MapView.cellSize * new Vector2(dx, dy) * (distance * (advance - retreat));
	}

	// The release is baked into the pose. Continue the projectile to the
	// neighbouring tile in map space, accounting for the isometric projection.
	private static void DrawShot(LooseView view, Vector2 ground, MapUnit.Appearance appearance, Clip clip) {
		Projectile shot = clip.Shot;
		float release = shot == Projectile.Arrow ? 0.5f : 0.534f;
		float t = (appearance.progress - release) / 0.16f;
		if (t < 0 || t >= 1) {
			return;
		}
		(int dx, int dy) = appearance.direction.ToCoordDiff();
		Vector2 step = MapView.cellSize * new Vector2(dx, dy);
		Vector2 axis = step.Normalized();
		float reach = clip.ShotReach ?? (shot == Projectile.Javelin ? 39 : 22);
		float projection = new Vector2(axis.X, 0.5f * axis.Y).Length();
		float start = reach * projection;
		Vector2 tip = ground + axis * Mathf.Lerp(start, step.Length() - 9, t);
		tip.Y -= Mathf.Lerp(clip.ShotHeight, 23, t) + 32 * t * (1 - t);
		if (shot == Projectile.Stone) {
			view.DrawCircle(tip, 1.6f, new Color("594633"), true, -1, true);
			return;
		}
		Vector2 velocity = step - axis * (start + 9) + Vector2.Down * (64 * t + clip.ShotHeight - 55);
		float length = shot == Projectile.Javelin ? 40 : 19;
		Vector2 along = velocity.Normalized();
		Vector2 tail = tip - along * length * projection;
		Vector2 neck = tip.Lerp(tail, 0.13f);
		Vector2 side = along.Orthogonal() * (shot == Projectile.Javelin ? 1.25f : 0.88f);
		view.DrawLine(tail, neck, new Color("694222"), shot == Projectile.Javelin ? 0.8f : 0.55f);
		view.DrawColoredPolygon([tip, neck + side, neck - side], new Color("63574b"));
		view.DrawColoredPolygon([tip, neck + side, neck], new Color("efe3c9"));
		if (shot == Projectile.Arrow) {
			view.DrawLine(tail, tail.Lerp(tip, 0.15f), new Color("d5bd85"), 1.1f);
		}
	}

	private static int FrameIndex(Clip clip, MapUnit unit, MapUnit.Appearance appearance, bool resting, bool disabled) {
		if (resting && appearance.action == Action.DEFAULT) {
			// Offset the breathing cycle so a formation doesn't move in unison.
			ulong phase = Time.GetTicksMsec() + (ulong)unit.id.GetN * 473;
			return disabled ? 0 : (int)(phase % 2400 * (ulong)clip.Frames / 2400);
		}
		float progress = appearance.progress;
		if (appearance.action == Action.RUN && !clip.SingleStride && appearance.direction is TileDirection.EAST or TileDirection.WEST) {
			// An east-west step spans twice the horizontal distance of a diagonal.
			progress = (progress * 2) % 1;
		}
		return Math.Clamp((int)(progress * clip.Frames), 0, clip.Frames - 1);
	}

	public bool TryDraw(LooseView view, UnitLayer.AnimationInstance inst, MapUnit unit, MapUnit.Appearance appearance,
			Vector2 center, Color color, out Vector2 barOffset) {
		barOffset = Vector2.Zero;
		entries ??= ReadManifest();
		string key = unit.unitType.civilopediaEntry;
		if (string.IsNullOrEmpty(key) || !entries.TryGetValue(key, out Entry entry) || entry == null) {
			return false;
		}

		var controller = view.mapView.game.animationController;
		bool resting = !controller.animTracker.hasCurrentAction(unit);
		float scale = (float)entry.Size / Math.Max(entry.Width, entry.Height);
		float width = entry.Width * scale;
		barOffset.X = -Math.Max(26, width / 2 + 5);
		Vector2 ground = center + new Vector2(0, 8) + MapView.cellSize * new Vector2(appearance.offsetX, appearance.offsetY);
		Action action = appearance.action;
		if (entry.PixelsPerMapPixel > 0 && entry.Animations != null &&
				entry.Animations.TryGetValue(action, out Clip clip) && clip != null) {
			TileDirection direction = appearance.direction == TileDirection.INVALID ? TileDirection.SOUTHEAST : appearance.direction;
			if (!clip.Sequences.TryGetValue(direction, out Sequence sequence)) {
				sequence = RegisterSequence(inst.sprite.SpriteFrames, key, action, direction, clip);
				clip.Sequences[direction] = sequence;
			}
			if (sequence != null) {
				int frame = FrameIndex(clip, unit, appearance, resting, controller.animTracker.endAllImmediately);
				if (action is Action.ATTACK1 or Action.DEFEND &&
						direction is TileDirection.WEST or TileDirection.NORTHWEST or TileDirection.SOUTHWEST) {
					barOffset.X = -barOffset.X;
				}
				if (clip.Lunge > 0) {
					Vector2 offset = LungeOffset(appearance, clip.Lunge);
					ground += offset;
					barOffset += offset;
				}
				scale = 1f / entry.PixelsPerMapPixel;
				if (barOffset.X < 0) {
					barOffset.X = Math.Min(barOffset.X, sequence.LeftEdge * scale - 4);
				}
				DrawShadow(view, ground, width, color);
				if (clip.Shot != Projectile.None) {
					DrawShot(view, ground, appearance, clip);
				}
				inst.SetPosition(ground + sequence.Offsets[frame] * scale);
				inst.ShowDetailed(sequence.Name, frame, scale, false, color);
				return true;
			}
		}

		if (!resting || string.IsNullOrEmpty(entry.Sheet)) {
			return false;
		}
		if (entry.AnimationName == null && !RegisterStill(inst.sprite.SpriteFrames, key, entry)) {
			entries.Remove(key);
			return false;
		}
		DrawShadow(view, ground, width, color);
		bool flip = appearance.direction is TileDirection.WEST or TileDirection.NORTHWEST or TileDirection.SOUTHWEST;
		inst.SetPosition(ground - new Vector2(0, entry.Height * scale / 2 - 3));
		inst.ShowDetailed(entry.AnimationName, 0, scale, flip, color);
		return true;
	}
}
