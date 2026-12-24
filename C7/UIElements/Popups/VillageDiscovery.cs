using C7GameData;
using Godot;
using static Localization;

public partial class VillageDiscovery : Popup {
	private readonly Tech technology;
	private readonly int era;

	public VillageDiscovery(Tech technology, int era) {
		this.technology = technology;
		this.era = era;
		alignment = BoxContainer.AlignmentMode.Center;
		margins = new Margins(top: 6);
		SizeFlagsVertical = SizeFlags.ShrinkBegin;
	}

	public override void _Ready() {
		const int width = 412;
		const int portraitHeight = 110;
		var overlay = GetParent<PopupOverlay>();
		var portrait = new TextureRect {
			Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Domestic, AdvisorHead.Mood.Happy, era),
			MouseFilter = MouseFilterEnum.Ignore,
		};
		portrait.Position = new Vector2(width - portrait.Texture.GetWidth() - 15, portraitHeight - portrait.Texture.GetHeight());
		AddChild(portrait);

		var text = new VBoxContainer { CustomMinimumSize = new Vector2(width - 102, 0) };
		text.AddThemeConstantOverride("separation", 1);
		var message = new Label {
			Text = Tr("The villagers shared their knowledge with us."),
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
		};
		message.AddThemeFontSizeOverride("font_size", 15);
		text.AddChild(message);
		var link = new LinkButton {
			Name = "Technology",
			Text = TrName(technology.Name),
			MouseDefaultCursorShape = CursorShape.PointingHand,
			SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
			TooltipText = Tr("What does this technology unlock?"),
		};
		var font = GetThemeFont("font", "LinkButton");
		int size = 16;
		while (size > 11 && font.GetStringSize(link.Text, fontSize: size).X > width - 102) size--;
		link.AddThemeFontSizeOverride("font_size", size);
		link.AddThemeColorOverride("font_color", new Color("173aab"));
		link.AddThemeColorOverride("font_hover_color", new Color("ad500c"));
		link.AddThemeColorOverride("font_focus_color", new Color("173aab"));
		link.Pressed += () => overlay.ShowTechnology(technology);
		text.AddChild(link);

		var row = new HBoxContainer { Position = new Vector2(26, portraitHeight + 54) };
		row.AddThemeConstantOverride("separation", 14);
		var icon = new TextureButton {
			TextureNormal = TextureLoader.Load("tech_icons.small", technology, useCache: true),
			IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.Scale,
			CustomMinimumSize = new Vector2(32, 32), SizeFlagsVertical = SizeFlags.ShrinkCenter,
			TooltipText = link.TooltipText, MouseDefaultCursorShape = CursorShape.PointingHand,
		};
		icon.Pressed += () => overlay.ShowTechnology(technology);
		row.AddChild(icon);
		row.AddChild(text);

		const int height = 152;
		AddTexture(width, portraitHeight + height);
		AddBackground(width, height, portraitHeight);
		var title = new Label {
			Text = Tr("Domestic Advisor"), HorizontalAlignment = HorizontalAlignment.Center,
			Position = new Vector2(0, portraitHeight + 5), Size = new Vector2(width, 32),
		};
		title.AddThemeFontSizeOverride("font_size", 21);
		AddChild(title);
		AddChild(row);
		AddConfirmButton(new Vector2(width - 58, portraitHeight + height - 39), overlay.OnHidePopup);
	}

	public override void _UnhandledKeyInput(InputEvent @event) {
		if (IsVisibleInTree() && @event.IsActionPressed("ui_accept")) {
			GetViewport().SetInputAsHandled();
			GetParent<PopupOverlay>().OnHidePopup();
		}
	}
}
