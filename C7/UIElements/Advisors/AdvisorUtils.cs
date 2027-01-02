using C7GameData;
using Godot;

public static class AdvisorUtils {
	public static TextureButton CreateExitButton(Control parent, Vector2? position = null) {
		Vector2 buttonPosition = position ?? new Vector2(952, 720);

		TextureButton btn = new Civ3TextureButton();
		TextureLoader.SetButtonTextures(btn, "ui.exit");
		btn.SetPosition(buttonPosition);
		parent.AddChild(btn);
		return btn;
	}

	public static TextureRect CreateAdvisorHead(Control parent, AdvisorHead.Advisor advisor, Vector2? position = null) {
		Vector2 headPosition = position ?? new Vector2(851, 0);

		TextureRect advisorHead = new();
		advisorHead.Texture = AdvisorHead.GetPopupImage(advisor, AdvisorHead.Mood.Happy, eraIndex: 0);
		advisorHead.SetPosition(headPosition);
		parent.AddChild(advisorHead);

		return advisorHead;
	}

	public static (TextureButton box, Label label) CreateAdvisorDialogBox(Control parent, Vector2? position = null) {
		Vector2 boxPosition = position ?? new Vector2(806, 110);
		Vector2 labelPosition = boxPosition + new Vector2(9, 9);

		ImageTexture dialogBoxTexture = TextureLoader.Load("advisors.dialog_box");
		TextureButton dialogBox = new TextureButton();
		dialogBox.TextureNormal = dialogBoxTexture;
		dialogBox.SetPosition(boxPosition);
		parent.AddChild(dialogBox);

		//TODO: Multi-line capabilities
		Label dialogBoxLabel = new();
		dialogBoxLabel.Text = Localization.Tr("You are running OpenCiv3!");
		dialogBoxLabel.SetPosition(labelPosition);
		if (TouchUI.Enabled) {
			dialogBoxLabel.Size = new(185, 110);
			dialogBoxLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			dialogBoxLabel.AddThemeFontSizeOverride("font_size", 14);
			dialogBoxLabel.ClipText = true;
		}
		parent.AddChild(dialogBoxLabel);

		return (dialogBox, dialogBoxLabel);
	}

	// The current research and how long it will take, e.g. "Bronze Working (5 turns)".
	public static string SummarizeScience(Player player, GameData gameData) {
		Tech tech = player.currentlyResearchedTech == null ? null : gameData.GetTech(player.currentlyResearchedTech);
		if (tech == null) {
			return Localization.Tr("Not selected (-- turns)");
		}
		int turns = player.EstimateTurnsToResearch(gameData, tech);
		if (turns == int.MaxValue) {
			return Localization.TrFormat("{0} (-- turns)", Localization.TrName(tech.Name));
		}
		return Localization.TrPlural("{1} ({0} turn)", "{1} ({0} turns)", turns, Localization.TrName(tech.Name));
	}

	public static Label CreateAdvisorTitle(Control parent, float containerWidth, string advisorTitleString) {
		// Measure the text that will actually be shown.
		advisorTitleString = Localization.Tr(advisorTitleString);
		if (TouchUI.Enabled) {
			// Leave room for the switcher and portrait even with long Russian titles.
			var title = new Label {
				Text = advisorTitleString, Position = new(164, 8), Size = new(666, 48),
				VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
				ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
			};
			title.AddThemeFontSizeOverride("font_size", 23);
			title.AddThemeColorOverride("font_color", new("392610"));
			parent.AddChild(title);
			if (parent.GetParent().GetParent() is Advisors advisors) advisors.AddSwitcher(parent);
			return title;
		}
		int bigFontSize = 26;
		// int middleFontSize = 20;
		int bigFontGlyphSpacing = 14;
		int bigFontGlyphSpaceSpacing = 22;

		FontFile regularFont = ResourceLoader.Load<FontFile>("res://Fonts/NotoSans-Regular.ttf");
		// Long titles, Russian ones above all, close up so that they don't run
		// under the advisor's portrait.
		while (bigFontGlyphSpacing > 0 && GetStringSizeWithCustomSpacing(regularFont, advisorTitleString, bigFontSize,
				bigFontGlyphSpacing, bigFontGlyphSpaceSpacing).X > containerWidth * .65f) {
			bigFontGlyphSpacing--;
			bigFontGlyphSpaceSpacing--;
		}
		Theme regularBigFontTheme = new();
		regularBigFontTheme.DefaultFont = regularFont;
		regularBigFontTheme.SetFontSize("font_size", "Label", bigFontSize);

		FontVariation fontVariation = new FontVariation
		{
			BaseFont = regularFont,
			SpacingGlyph = bigFontGlyphSpacing,
			SpacingSpace = bigFontGlyphSpaceSpacing,
		};

		Theme regularThemeWithCustomSpacing = new Theme();
		regularThemeWithCustomSpacing.SetFont("font", "Label", fontVariation);
		regularThemeWithCustomSpacing.SetFontSize("font_size", "Label", bigFontSize);

		float advisorTitleStringWidth = GetStringSizeWithCustomSpacing(regularFont, advisorTitleString, bigFontSize,
			bigFontGlyphSpacing, bigFontGlyphSpaceSpacing).X;

		float advisorTitleOffsetLeft = (containerWidth / 2.0f) - (advisorTitleStringWidth) / 2.0f;

		Label advisorTitle = new() {
			Text = advisorTitleString,
			OffsetLeft = advisorTitleOffsetLeft,
			OffsetTop = 15,
			Theme = regularThemeWithCustomSpacing,
		};
		parent.AddChild(advisorTitle);

		return advisorTitle;
	}

	private static Vector2 GetStringSizeWithCustomSpacing(Font font, string input, int fontSize = 16, int glyphSpacing = 0, int glyphSpaceSpacing = 0) {

		float extraSpacing = 0.0f;
		for (int i = 0; i < input.Length; i++) {
			if (i < input.Length - 1) {
				if (char.IsWhiteSpace(input[i]) && glyphSpaceSpacing > 0) {
					extraSpacing += glyphSpaceSpacing;
				} else {
					extraSpacing += glyphSpacing;
				}
			}
		}

		Vector2 originalSize = font.GetStringSize(input, fontSize: fontSize);
		return new Vector2(originalSize.X + extraSpacing, originalSize.Y);
	}
}
