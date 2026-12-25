using C7Engine;
using Godot;
using static Localization;

public partial class WonderCelebration : Popup {
	private readonly MsgWonderCompleted notice;

	public WonderCelebration(MsgWonderCompleted notice) {
		this.notice = notice;
		alignment = BoxContainer.AlignmentMode.Center;
		margins = new Margins();
		SizeFlagsVertical = SizeFlags.ShrinkCenter;
		CustomMinimumSize = new(526, 556);
	}

	public override void _Ready() {
		AddBackground(526, 556);
		var building = notice.building;
		var header = CityArt.Caption(this, TrName(building.name), new(16, 12), new(494, 68), 24);
		header.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		header.MaxLinesVisible = 2;
		var frame = new ColorRect { Color = new("72532a"), Position = new(83, 84), Size = new(360, 360) };
		AddChild(frame);
		var reveal = new Control { Position = new(3, 3), Size = new(354, 0), ClipContents = true };
		frame.AddChild(reveal);
		var art = CityArt.Picture(reveal, CityArt.Illustration(building), Vector2.Zero, new(354, 354));
		art.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
		var caption = CityArt.Caption(this, TrFormat(building.IsGreatWonder()
			? "Great Wonder completed in {0}" : "Small Wonder completed in {0}", notice.cityName),
			new(12, 448), new(502, 42), 17);
		CityArt.CloseButton(this, new(205, 494));

		// A single reveal, with a bright edge passing over the artwork.
		// Closing the popup also stops the tween, even during the first frame.
		var gleam = new ColorRect { Position = new(3, 3), Size = new(354, 3), Color = new("ffe89d") };
		frame.AddChild(gleam);
		caption.Modulate = new Color(1, 1, 1, 0);
		var tween = CreateTween().SetParallel().SetTrans(Tween.TransitionType.Sine);
		tween.TweenProperty(reveal, "size:y", 354f, .85);
		tween.TweenProperty(gleam, "position:y", 355f, .85);
		tween.TweenProperty(gleam, "modulate:a", 0f, .3).SetDelay(.65);
		tween.TweenProperty(caption, "modulate:a", 1f, .4).SetDelay(.45);
	}
}
