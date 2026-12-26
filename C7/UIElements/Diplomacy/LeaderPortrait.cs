using System;
using ConvertCiv3Media;
using Godot;

// The large portrait of a leader in diplomacy. Its FLC runs from a friendly
// face to an angry one; when the leader's mood changes, or shows for the
// first time, the face moves through the frames in between.
public partial class LeaderPortrait : TextureRect {
	// Most of the original files ask for 71 ms a frame. Some ask for none.
	private const double SecondsPerFrame = 0.071;

	// The face left on screen, so that moving between the screens of one
	// conversation doesn't start it again. Holds just one leader's frames.
	private static (string path, Flic flic, int frame) current;

	private ImageTexture _texture;
	private int _target;
	private double _elapsed;

	/// Throws if the file is missing or isn't an FLC we can read.
	public void ShowLeader(string path, LeaderHead.Mood mood) {
		if (current.path != path) {
			var flic = new Flic(path);
			current = (path, flic, FrameOf(flic, LeaderHead.Mood.Neutral));
		}
		_target = FrameOf(current.flic, mood);
		Texture = _texture = ImageTexture.CreateFromImage(Render());
	}

	private static int FrameOf(Flic flic, LeaderHead.Mood mood) => (flic.FramesPerAnimation - 1) * ((int)mood + 1) / 4;

	public override void _Process(double delta) {
		if (_texture == null || current.frame == _target) return;
		_elapsed += delta;
		int steps = (int)(_elapsed / SecondsPerFrame);
		if (steps == 0) return;
		_elapsed -= steps * SecondsPerFrame;
		int left = _target - current.frame;
		current.frame += Math.Sign(left) * Math.Min(steps, Math.Abs(left));
		using Image image = Render();
		_texture.Update(image);
	}

	private static Image Render() {
		Flic flic = current.flic;
		byte[] pixels = flic.Images[0, current.frame];
		// All 256 colours are opaque, including the unit tint slots.
		byte[] rgb = new byte[pixels.Length * 3];
		for (int i = 0; i < pixels.Length; ++i) {
			for (int c = 0; c < 3; ++c) rgb[i * 3 + c] = flic.Palette[pixels[i], c];
		}
		return Image.CreateFromData(flic.Width, flic.Height, false, Image.Format.Rgb8, rgb);
	}
}
