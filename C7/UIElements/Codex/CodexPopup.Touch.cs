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
		Link(Tr("Search"), 622, () => {
			CloseAlphabet();
			if (current.Kind != PageKind.Index) Navigate(new Page(PageKind.Index, null, null, false));
			var field = pageLayer.GetNode<LineEdit>("ArticleSearch");
			field.GrabFocus();
			field.Edit();
			field.SelectAll();
		});
	}

	private static string SearchKey(string value) => value.Trim().ToUpperInvariant().Replace('Ё', 'Е');

	private void AddSearchField(ScrollContainer scroll) {
		scroll.Position += new Vector2(0, 56);
		scroll.Size -= new Vector2(0, 56);
		var field = new LineEdit {
			Name = "ArticleSearch", Position = new(ListLeft, ListTop), Size = new(ListWidth, 48),
			PlaceholderText = Tr("Search article titles"), ClearButtonEnabled = true,
			MaxLength = 100, Text = current.Query
		};
		field.AddThemeFontSizeOverride("font_size", 17);
		pageLayer.AddChild(field);
		var empty = MakeLabel(Tr("No matching articles"), 16, BodyTextColor);
		empty.Position = new(ListLeft + 8, ListTop + 72);
		pageLayer.AddChild(empty);
		// Keep the index controls alive while typing, including the keyboard focus.
		var targets = listRows.Select(item => (key: SearchKey(item.name), item.row)).ToArray();
		void Filter(string text) {
			current = current with { Query = text };
			string query = SearchKey(text);
			int matches = 0;
			foreach (var (key, row) in targets) {
				row.Visible = key.Contains(query);
				if (row.Visible) matches++;
			}
			empty.Visible = matches == 0;
			scroll.ScrollVertical = 0;
		}
		field.TextChanged += Filter;
		field.TextSubmitted += _ => field.ReleaseFocus();
		Filter(field.Text);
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
		var names = current.Kind == PageKind.Index
			? listRows.Where(item => item.row.Visible).Select(item => item.name)
			: entries.Select(a => a.Name);
		var initials = names.Where(name => !string.IsNullOrWhiteSpace(name))
			.Select(name => char.ToUpperInvariant(name.TrimStart()[0])).Where(char.IsLetterOrDigit)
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
