using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

// Regions on the Civilopedia technology sheet, in the popup's 1024x768 canvas.
public partial class CodexPopup {
	private void DrawTechnology(CodexArticle entry, bool hasSheet) {
		if (!hasSheet) {
			foreach (int y in new[] { 232, 516 }) {
				pageLayer.AddChild(new ColorRect {
					Position = new Vector2(199, y), Size = new Vector2(472, 2),
					Color = new Color("897957"), MouseFilter = MouseFilterEnum.Ignore,
				});
			}
		}

		string summary = entry.Body;
		if (string.IsNullOrWhiteSpace(summary)) {
			summary = string.Join("\n", entry.Links.Summary);
		}
		var text = CreateArticleLabel(summary);
		text.Position = new Vector2(225, 125);
		text.Size = new Vector2(433, 98);
		text.VerticalAlignment = VerticalAlignment.Center;
		pageLayer.AddChild(text);

		TechnologyHeading(199, 252, Tr("REQUIRES"), hasSheet);
		TechnologyHeading(545, 252, Tr("ALLOWS"), hasSheet);
		DrawDependencies(entry);
		TechnologyHeading(199, 535, Tr("ALLOWS"), hasSheet);
		DrawUnlocks(entry, hasSheet);
	}

	private ScrollContainer TechnologyScroll(int x, int y, int width, int height) {
		var scroll = new ScrollContainer {
			Position = new Vector2(x, y), Size = new Vector2(width, height),
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		};
		pageLayer.AddChild(scroll);
		return scroll;
	}

	private void TechnologyHeading(int x, int y, string title, bool hasSheet) {
		var label = MakeLabel(title, 14, Colors.Black);
		label.Position = new Vector2(x, y);
		label.Size = new Vector2(126, 16);
		label.HorizontalAlignment = HorizontalAlignment.Center;
		label.VerticalAlignment = VerticalAlignment.Center;
		if (!hasSheet) label.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("fffcf2") });
		pageLayer.AddChild(label);
	}

	private void DrawDependencies(CodexArticle entry) {
		var techs = Articles(CodexSection.Technologies);
		var before = techs.Where(t => entry.Links.Requires.Contains(t.TechnologyId)).ToList();
		var after = techs.Where(t => entry.Links.LeadsTo.Contains(t.TechnologyId)).ToList();
		int rows = Math.Max(before.Count, after.Count);
		bool compact = rows > 3;
		int spacing = compact ? 56 : 75;
		int height = Math.Max(228, rows * spacing);
		var graph = new Control { CustomMinimumSize = new Vector2(440, height) };
		var scroll = TechnologyScroll(210, 275, 457, 232);
		scroll.AddChild(graph);

		const int centerX = 225;
		int centerY = height / 2 - (compact ? 8 : 9);
		void DrawSide(List<CodexArticle> related, int direction) {
			bool wide = compact || related.Count > 1 || related.Any(t => t.Name.Length > 13);
			int x = centerX + direction * (wide ? 137 : 121);
			int joint = centerX + direction * 60;
			for (int i = 0; i < related.Count; ++i) {
				int y = centerY + (2 * i + 1 - related.Count) * spacing / 2;
				graph.AddChild(new Line2D {
					Width = 1, DefaultColor = BodyTextColor,
					Points = [new(centerX + direction * 20, centerY), new(joint, centerY),
						new(joint, y), new(x - direction * 20, y)],
				});
				AddArticleIcon(graph, related[i], x, y, wide ? 148 : 116, compact ? IconKind.Compact : IconKind.Related);
			}
		}
		DrawSide(before, -1);
		DrawSide(after, 1);
		AddArticleIcon(graph, entry, centerX, centerY, 116, IconKind.Current, string.Join("\n", entry.StatLines));
		if (height > scroll.Size.Y) {
			scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, (height - (int)scroll.Size.Y) / 2);
		}
	}

	private string UnlockTitle(CodexSection section) => section switch {
		CodexSection.Resources => Tr("Resources", "Codex"),
		CodexSection.TerrainImprovements => Tr("Actions"),
		CodexSection.Governments => Tr("Government", "Codex"),
		CodexSection.CityImprovements => Tr("Buildings"),
		CodexSection.GreatWonders or CodexSection.SmallWonders => Tr("Wonders"),
		_ => CodexCatalog.SectionTitle(section),
	};

	private void DrawUnlocks(CodexArticle entry, bool hasSheet) {
		var panel = new Control { CustomMinimumSize = new Vector2(432, 0) };
		var scroll = TechnologyScroll(219, 560, 449, 155);
		scroll.AddChild(panel);
		int y = 3;
		foreach (var group in entry.Links.Unlocks.GroupBy(u => UnlockTitle(u.Section))) {
			var label = MakeLabel("", 12, Colors.Black);
			label.Position = new Vector2(3, y);
			label.ClipText = true;
			label.Size = new Vector2(77, 16);
			label.Text = group.Key;
			panel.AddChild(label);

			foreach (var row in group.Chunk(3)) {
				int cellWidth = 342 / row.Length;
				int column = 0;
				foreach (var unlock in row) {
					var section = Articles(unlock.Section);
					var target = section.Find(a => a.Name == unlock.Name && a.Key == unlock.Key)
						?? section.Find(a => !string.IsNullOrEmpty(unlock.Key) && a.Key == unlock.Key);
					if (target == null) continue;
					int x = 86 + column++ * cellWidth + cellWidth / 2;
					AddArticleIcon(panel, target, x, y + 17, cellWidth - 2, IconKind.Unlock, unlock.Tooltip);
				}
				y += 50;
			}
		}
		panel.CustomMinimumSize = new Vector2(432, y);
		// The sheet has three painted tabs. Keep the labels on paper when a
		// scenario adds enough unlocks to scroll past those fixed positions.
		if (!hasSheet || y > scroll.Size.Y) {
			if (hasSheet) {
				var paper = new TextureRect {
					Texture = new AtlasTexture { Atlas = backgroundArt.Texture, Region = new Rect2(360, 560, 100, 155) },
					Position = new Vector2(207, 560), MouseFilter = MouseFilterEnum.Ignore,
				};
				pageLayer.AddChild(paper);
				pageLayer.MoveChild(paper, scroll.GetIndex());
			}
			foreach (var label in panel.GetChildren().OfType<Label>()) {
				label.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("fffcf2") });
			}
		}
	}

	private enum IconKind { Current, Related, Compact, Unlock }

	private void AddArticleIcon(Control parent, CodexArticle target, int x, int y, int width,
			IconKind kind, string tooltip = null) {
		bool isUnlock = kind == IconKind.Unlock;
		bool compact = isUnlock || kind == IconKind.Compact;
		int fontSize = compact ? 12 : 13;
		var caption = MakeLabel("", fontSize, Colors.Black);
		caption.AutowrapMode = compact ? TextServer.AutowrapMode.Off : TextServer.AutowrapMode.WordSmart;
		caption.ClipText = true;
		caption.HorizontalAlignment = HorizontalAlignment.Center;
		caption.MaxLinesVisible = compact ? 1 : 2;
		caption.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		caption.AddThemeConstantOverride("line_spacing", -2);
		var font = caption.GetThemeFont("font");
		int nameWidth = (int)Math.Ceiling(font.GetStringSize(target.Name, fontSize: fontSize).X);
		int captionWidth = isUnlock ? Math.Clamp(nameWidth + 2, 36, width) : width;
		int height = nameWidth > width && !compact ? 70 : isUnlock ? 50 : 54;
		caption.Position = new Vector2(0, isUnlock ? 34 : 36);
		caption.Size = new Vector2(captionWidth, compact ? 20 : 36);
		caption.Text = target.Name;

		var button = MakeFlatButton("", 12);
		button.Position = new Vector2(x - width / 2, y - 18);
		button.Size = new Vector2(captionWidth, height);
		button.TooltipText = tooltip ?? target.Name;
		button.Disabled = kind == IconKind.Current;
		parent.AddChild(button);

		var border = new ColorRect {
			Color = new Color("948978"), MouseFilter = MouseFilterEnum.Ignore,
			Position = new Vector2(captionWidth / 2 - 18, 0), Size = new Vector2(36, 36),
		};
		button.AddChild(border);
		var icon = target.SmallIcon ?? target.Icon ?? CodexCatalog.SectionIcon(target.Section, large: false);
		if (icon != null) {
			border.AddChild(new TextureRect {
				Texture = icon, Position = new Vector2(2, 2), Size = new Vector2(32, 32),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				MouseFilter = MouseFilterEnum.Ignore,
			});
		} else {
			var initial = MakeLabel(target.Name[..1], 20, Colors.White);
			initial.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
			initial.HorizontalAlignment = HorizontalAlignment.Center;
			initial.VerticalAlignment = VerticalAlignment.Center;
			border.AddChild(initial);
		}

		button.AddChild(caption);
		if (button.Disabled) return;
		button.MouseDefaultCursorShape = CursorShape.PointingHand;
		button.MouseEntered += () => border.Color = Colors.Yellow;
		button.MouseExited += () => border.Color = new Color("948978");
		button.Pressed += () => Navigate(new Page(PageKind.Entry, target.Section, target, false));
	}
}
