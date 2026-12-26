using System.Linq;
using Godot;

public partial class CodexPopup {
	private Panel alphabet;

	private void TouchNavigation() {
		void Arrow(TextureButton button, int x, int y) {
			button.Position = new(x, y);
			button.Size = new(48, 44);
			button.StretchMode = TextureButton.StretchModeEnum.KeepCentered;
			button.FocusMode = FocusModeEnum.None;
		}
		Arrow(backButton, 407, 21);
		Arrow(forwardButton, 463, 21);
		Arrow(upButton, 735, 335);
		Arrow(previousButton, 706, 386);
		Arrow(nextButton, 764, 386);
		descriptionButton.Position = new(697, 210);
		descriptionButton.Size = new(124, 44);
		descriptionLabel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		descriptionLabel.AddThemeFontSizeOverride("font_size", 15);

		void Link(string text, int y, System.Action action) {
			var button = MakeFlatButton(text, 15);
			button.Position = new(698, y);
			button.Size = new(122, 48);
			button.Flat = false;
			button.AddThemeStyleboxOverride("normal", Paper());
			button.AddThemeColorOverride("font_color", new("155635"));
			button.Pressed += action;
			AddChild(button);
		}
		Link(Tr("Alphabet"), 454, ToggleAlphabet);
		Link(Tr("All articles"), 510, () => Navigate(new Page(PageKind.Index, null, null, false)));
		Link(Tr("Sections"), 566, () => Navigate(new Page(PageKind.Main, null, null, false)));
	}

	private static StyleBoxFlat Paper() {
		var style = new StyleBoxFlat { BgColor = new("fff1cf"), BorderColor = new("90754f") };
		style.SetBorderWidthAll(1);
		return style;
	}

	private void CloseAlphabet() {
		if (alphabet == null) return;
		alphabet.Hide();
		alphabet.QueueFree();
		alphabet = null;
	}

	private void ToggleAlphabet() {
		if (alphabet != null) {
			CloseAlphabet();
			return;
		}
		// Respect translated and mixed-language scenarios. Only offer initials
		// for which there is actually an article in the current section.
		var entries = current.Section is { } section ? Articles(section) : AllArticles();
		var initials = entries.Where(a => !string.IsNullOrWhiteSpace(a.Name))
			.Select(a => char.ToUpperInvariant(a.Name.TrimStart()[0])).Where(char.IsLetterOrDigit)
			.Distinct().OrderBy(c => c).ToList();
		alphabet = new Panel { Position = new(ListLeft, ListTop), Size = new(ListWidth, ListHeight) };
		alphabet.AddThemeStyleboxOverride("panel", Paper());
		AddChild(alphabet);
		var title = MakeLabel(nameLabel.Text, 17, BodyTextColor);
		title.Position = new(20, 13);
		title.Size = new(405, 34);
		title.ClipText = true;
		title.HorizontalAlignment = HorizontalAlignment.Center;
		alphabet.AddChild(title);
		var scroll = new ScrollContainer {
			Position = new(18, 56), Size = new(424, 456),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
		};
		alphabet.AddChild(scroll);
		var grid = new GridContainer { Columns = 7 };
		grid.AddThemeConstantOverride("h_separation", 8);
		grid.AddThemeConstantOverride("v_separation", 8);
		scroll.AddChild(grid);
		foreach (char letter in initials) {
			var key = MakeFlatButton(letter.ToString(), 20);
			key.CustomMinimumSize = new(50, 48);
			key.Flat = false;
			key.AddThemeStyleboxOverride("normal", Paper());
			key.Pressed += () => {
				CloseAlphabet();
				GoToLetter(letter);
			};
			grid.AddChild(key);
		}
		var cancel = MakeFlatButton(Tr("Cancel"), 16);
		cancel.Position = new(126, 524);
		cancel.Size = new(200, 48);
		cancel.Flat = false;
		cancel.AddThemeStyleboxOverride("normal", Paper());
		cancel.Pressed += CloseAlphabet;
		alphabet.AddChild(cancel);
	}

	private void SaveScroll() {
		if (!TouchUI.Enabled || historyIndex < 0) return;
		history[historyIndex] = (current, pageLayer.GetChildren().OfType<ScrollContainer>()
			.Select(scroll => scroll.ScrollVertical).ToArray());
	}

	private void RestorePage() {
		var (page, offsets) = history[historyIndex];
		DrawPage(page);
		if (offsets == null) return;
		int i = 0;
		foreach (var scroll in pageLayer.GetChildren().OfType<ScrollContainer>()) {
			if (i >= offsets.Length) break;
			scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offsets[i++]);
		}
	}
}
