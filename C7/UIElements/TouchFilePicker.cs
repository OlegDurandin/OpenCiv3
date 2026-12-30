using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using static TouchFiles;

public partial class TouchFilePicker : CanvasLayer {
	private const int Pitch = 78;
	private const string Ink = "11262f", Surface = "1c3741", Teal = "205557", Gold = "f4cf87",
		Paper = "fff9ea", Muted = "b6cdd0", Edge = "38545d";
	private readonly Font bold = GD.Load<Font>("res://Fonts/NotoSans-Bold.ttf");
	private readonly Dictionary<Group, Button> tabs = [];
	private readonly List<Action<int>> rows = [];
	private readonly List<Entry> files = [];
	private List<Entry> matches = [];
	private readonly Control body = new() { MouseFilter = Control.MouseFilterEnum.Pass };
	private readonly ScrollContainer scroll = new() {
		Name = "FileList", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
		SizeFlagsVertical = Control.SizeFlags.ExpandFill, ScrollDeadzone = 8
	};
	private LineEdit field;
	private Label detail, empty, error;
	private Button submit, clear;
	private VBoxContainer content;
	private Control confirmation;
	private Entry selected;
	private Group group;
	private bool saving, scenarios;
	private string root, suggestion;
	internal event Action<string> Chosen;
	internal event Action Canceled;

	internal void Open(string directory, bool save, bool scenario, string initialName) {
		Name = "TouchFilePicker";
		Layer = 100;
		root = directory;
		saving = save;
		scenarios = scenario;
		suggestion = TurnTitle(Path.GetFileNameWithoutExtension(initialName) ?? "", Tr("Turn {0}"));
		GetViewport().GuiReleaseFocus();

		var dim = new ColorRect { Color = new Color("020b13b8") };
		AddChild(dim);
		dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var panel = new PanelContainer();
		dim.AddChild(panel);
		panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		panel.AnchorLeft = panel.AnchorTop = 0.05f;
		panel.AnchorRight = panel.AnchorBottom = 0.95f;
		panel.AddThemeStyleboxOverride("panel", Box(Ink, "aa9262", 20, 24, 19));
		content = new VBoxContainer();
		content.AddThemeConstantOverride("separation", 14);
		panel.AddChild(content);

		var header = Bar(content);
		var compass = new Control { CustomMinimumSize = new Vector2(48, 50) };
		compass.Draw += () => DrawCompass(compass);
		header.AddChild(compass);
		Write(header, Tr(scenarios ? "Scenarios" : saving ? "Save Game" : "Load Game"), 29, Paper, true)
			.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		if (!saving) AddField(header);
		Command(header, "Cancel", Tr("Cancel"), () => Canceled?.Invoke(), 132);

		error = Write(content, "", 17, "ffbda9");
		error.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		error.MaxLinesVisible = 2;
		error.Hide();
		try {
			if (scenarios) Directory.CreateDirectory(Path.Combine(root, "Scenarios"));
			files.AddRange(scenarios ? Scenarios(root) : Saves(root, saving));
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			ShowError(Tr("Could not read the folder."));
		}
		if (saving) {
			var bar = Bar(content);
			AddField(bar);
			Command(bar, "SuggestName", Tr("Suggest name"), () => SetName(suggestion), 194);
			submit = Command(bar, "Submit", Tr("Save"), Save, 204, true);
			detail = Write(content, "", 17, Muted);
		} else {
			var bar = Bar(content);
			Group[] groups = scenarios ? [Group.Campaign, Group.Intro, Group.Other] :
				[Group.Manual, Group.Automatic, Group.Imported];
			foreach (var g in groups) {
				int count = files.Count(f => f.Group == g);
				var tab = Command(bar, g.ToString(), $"{GroupName(g)}   {count}", () => Filter(g), 0);
				tab.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
				tab.ToggleMode = true;
				tabs.Add(g, tab);
			}
			group = files.FirstOrDefault()?.Group ?? groups[0];
		}
		content.AddChild(scroll);
		scroll.AddChild(body);
		empty = Write(body, "", 19, Muted);
		empty.HorizontalAlignment = HorizontalAlignment.Center;
		empty.VerticalAlignment = VerticalAlignment.Center;
		empty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		empty.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		body.SizeFlagsHorizontal = body.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
		scroll.Resized += RefreshRows;
		scroll.GetVScrollBar().ValueChanged += _ => RefreshRows();

		if (!saving) {
			var footer = Bar(content);
			detail = Write(footer, "", 17, Muted);
			detail.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
			detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
			detail.CustomMinimumSize = new Vector2(0, 52);
			detail.VerticalAlignment = VerticalAlignment.Center;
			detail.MaxLinesVisible = 2;
			detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			submit = Command(footer, "Submit", Tr(scenarios ? "Set up scenario" : "Load save"),
				() => { if (selected != null) Chosen?.Invoke(selected.Path); }, 252, true);
		}
		Filter(group);
		if (saving) SetName(suggestion);
	}

	private void AddField(Container parent) {
		field = new LineEdit {
			Name = saving ? "SaveName" : "Search", PlaceholderText = Tr(saving ? "Save name" : "Search"),
			CustomMinimumSize = new Vector2(saving ? 0 : 330, 52),
			SizeFlagsHorizontal = saving ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
			ExpandToTextLength = false, SelectAllOnFocus = saving
		};
		foreach (string state in new[] { "normal", "focus" }) {
			var style = Box("0b1d26", state == "normal" ? Edge : Gold, 10, 15);
			style.ContentMarginRight = 58;
			field.AddThemeStyleboxOverride(state, style);
		}
		field.AddThemeFontSizeOverride("font_size", 19);
		field.AddThemeColorOverride("font_color", new Color(Paper));
		field.AddThemeColorOverride("font_placeholder_color", new Color(Muted));
		field.AddThemeColorOverride("caret_color", new Color(Gold));
		field.TextSubmitted += _ => field.ReleaseFocus();
		parent.AddChild(field);
		clear = Command(field, "Clear", "×", () => {
			field.Clear();
			field.GrabFocus();
		}, 52);
		clear.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.RightWide);
		clear.OffsetLeft = -52;
		clear.OffsetRight = 0;
		clear.Flat = true;
		clear.Visible = saving;
		clear.AddThemeFontSizeOverride("font_size", 26);
		clear.TooltipText = Tr("Clear");
		field.TextChanged += text => {
			clear.Visible = text.Length > 0;
			error.Hide();
			if (saving) UpdateSave(); else Filter(group);
		};
	}

	private string GroupName(Group value) => value switch {
		Group.Campaign => Tr("Campaigns"),
		Group.Intro => Tr("Intro scenarios"),
		Group.Other => Tr("Other scenarios"),
		Group.Manual => Tr("Manual saves"),
		Group.Automatic => Tr("Autosaves"),
		_ => "Civilization III"
	};

	private string Title(Entry item) {
		if (item.Number.HasValue) return Tr(item.Name[(item.Name.IndexOf(' ') + 1)..]);
		if (item.Group == Group.Automatic)
			return item.Name == "Resume" ? Tr("Suspended game") : TurnTitle(item.Name, Tr("Turn {0}"));
		return item.Name;
	}

	private void Filter(Group value) {
		group = value;
		foreach (var (key, tab) in tabs) tab.SetPressedNoSignal(key == group);
		string query = saving ? "" : field.Text.Trim();
		matches = files.Where(f => f.Group == group && (query.Length == 0 || f.Matches(query, Title(f)))).ToList();
		scroll.ScrollVertical = 0;
		body.CustomMinimumSize = new Vector2(0, Pitch * matches.Count);
		empty.Visible = matches.Count == 0;
		empty.Text = query.Length > 0 ? Tr("No matches in this tab.") : scenarios
			? Tr("No scenarios here. Add BIQ files to Civ3/Conquests/Scenarios.")
			: saving ? Tr("Your first save will appear here.") : Tr("No saves in this tab.");
		if (!saving) Select(matches.FirstOrDefault());
		else RefreshRows();
	}

	private void RefreshRows() {
		// Recycle just the visible rows, including the partially scrolled edges.
		int first = scroll.ScrollVertical / Pitch;
		int capacity = Math.Min(matches.Count, Mathf.CeilToInt(scroll.Size.Y / Pitch) + 1);
		while (rows.Count < capacity) rows.Add(NewRow());
		for (int i = 0; i < rows.Count; i++) rows[i](first + i);
	}

	private Action<int> NewRow() {
		Entry item = null;
		var button = Command(body, "File" + rows.Count, "", () => {
			if (item == null) return;
			field.ReleaseFocus();
			error.Hide();
			if (saving) SetName(item.Name); else Select(item);
		}, 0);
		button.ToggleMode = true;
		button.MouseFilter = Control.MouseFilterEnum.Pass;
		button.AnchorRight = 1;
		button.OffsetRight = 0;
		button.OffsetBottom = Pitch - 8;
		var line = Bar(button);
		line.MouseFilter = Control.MouseFilterEnum.Ignore;
		line.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		line.OffsetLeft = 17;
		line.OffsetRight = -19;
		var badge = Write(line, "", 16, Gold, true);
		badge.CustomMinimumSize = new Vector2(56, 0);
		badge.HorizontalAlignment = HorizontalAlignment.Center;
		var names = new VBoxContainer {
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		names.AddThemeConstantOverride("separation", 0);
		line.AddChild(names);
		var title = Write(names, "", 19, Paper, true);
		var subtitle = Write(names, "", 15, Muted);
		title.TextOverrunBehavior = subtitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		var stamp = Write(line, "", 17, Muted);
		var check = Write(line, "", 24, Gold, true);
		check.CustomMinimumSize = new Vector2(32, 0);
		return index => {
			button.Visible = index < matches.Count;
			if (!button.Visible) { item = null; return; }
			button.Position = new Vector2(0, Pitch * index);
			if (item != matches[index]) {
				item = matches[index];
				title.Text = Title(item);
				subtitle.Text = scenarios ? item.Relative : item.Folder;
				subtitle.Visible = subtitle.Text.Length > 0;
				badge.Text = item.Number?.ToString("00") ??
					(scenarios ? "BIQ" : item.Group == Group.Imported ? "SAV" : "C7");
				stamp.Text = scenarios ? "" : item.Modified.ToString("dd.MM.yyyy   HH:mm");
			}
			button.SetPressedNoSignal(item == selected);
			check.Text = item == selected ? "✓" : "";
		};
	}

	private void Select(Entry item) {
		selected = item;
		detail.Text = item == null ? "" : scenarios ? Title(item) :
			item.Group == Group.Automatic ? Title(item) + "\n" + item.Folder : item.Relative;
		submit.Disabled = item == null;
		RefreshRows();
	}

	private void SetName(string name) {
		field.Text = name;
		clear.Visible = name.Length > 0;
		error.Hide();
		UpdateSave();
	}

	private void UpdateSave() {
		string path = SavePath(root, field.Text, files);
		selected = files.FirstOrDefault(e => e.Path == path);
		submit.Disabled = path == null;
		detail.Text = path == null ? Tr("Enter a valid save name without folder separators.")
			: selected == null ? Tr("Use this name or tap a save below to replace it.")
			: Tr("You will be asked before replacing this save.");
		RefreshRows();
	}

	private void Save() {
		field.ReleaseFocus();
		string path = SavePath(root, field.Text, files);
		if (path == null) return;
		if (!File.Exists(path)) {
			Chosen?.Invoke(path);
			return;
		}
		content.Hide();
		confirmation = new CenterContainer { Name = "Confirmation" };
		content.GetParent().AddChild(confirmation);
		var box = new VBoxContainer { CustomMinimumSize = new Vector2(680, 0) };
		box.AddThemeConstantOverride("separation", 24);
		confirmation.AddChild(box);
		Write(box, Tr("Replace this save?"), 28, Gold, true).HorizontalAlignment = HorizontalAlignment.Center;
		var filename = Write(box, Path.GetFileName(path), 21, Paper);
		filename.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		filename.HorizontalAlignment = HorizontalAlignment.Center;
		var actions = Bar(box);
		Command(actions, "Back", Tr("Back"), Back, 0).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		Command(actions, "Replace", Tr("Replace save"), () => {
			Back();
			Chosen?.Invoke(path);
		}, 0, true).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
	}

	private void Back() {
		confirmation.QueueFree();
		confirmation = null;
		content.Show();
	}

	internal void ShowError(string message) {
		error.Text = message;
		error.Show();
	}

	public override void _Input(InputEvent input) {
		if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
		GetViewport().SetInputAsHandled();
		if (confirmation != null) Back();
		else if (field.HasFocus()) field.ReleaseFocus();
		else Canceled?.Invoke();
	}

	private static StyleBoxFlat Box(string color, string border, int radius, int x = 0, int y = 0) {
		var style = new StyleBoxFlat { BgColor = new Color(color), BorderColor = new Color(border),
			ContentMarginLeft = x, ContentMarginRight = x, ContentMarginTop = y, ContentMarginBottom = y };
		style.SetBorderWidthAll(1);
		style.SetCornerRadiusAll(radius);
		return style;
	}

	private static HBoxContainer Bar(Control parent) {
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 12);
		parent.AddChild(bar);
		return bar;
	}

	private Label Write(Control parent, string text, int size, string color, bool strong = false) {
		var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore,
			AutoTranslateMode = AutoTranslateModeEnum.Disabled };
		label.AddThemeFontSizeOverride("font_size", size);
		label.AddThemeColorOverride("font_color", new Color(color));
		if (strong) label.AddThemeFontOverride("font", bold);
		parent.AddChild(label);
		return label;
	}

	private Button Command(Control parent, string name, string text, Action action, int width, bool primary = false) {
		var button = new Button { Name = name, Text = text, CustomMinimumSize = new Vector2(width, 52),
			FocusMode = Control.FocusModeEnum.Click };
		button.AddThemeFontOverride("font", bold);
		button.AddThemeFontSizeOverride("font_size", 18);
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" }) {
			bool down = state.Contains("pressed");
			bool disabled = state == "disabled";
			string fill = disabled ? Surface : primary ? down ? "d8a55f" : Gold : down ? Teal : Surface;
			string border = !disabled && (primary || down) ? Gold : state == "hover" ? Muted : Edge;
			button.AddThemeStyleboxOverride(state, Box(fill, border, 10));
			string key = state == "normal" ? "font_color" : $"font_{state}_color";
			button.AddThemeColorOverride(key, new Color(disabled ? "869da3" : primary ? Ink : down ? Gold : Paper));
		}
		button.AddThemeColorOverride("font_focus_color", new Color(primary ? Ink : Paper));
		button.Pressed += action;
		parent.AddChild(button);
		return button;
	}

	private static void DrawCompass(Control control) {
		var center = control.Size / 2;
		var gold = new Color(Gold);
		control.DrawArc(center, 16, 0, Mathf.Tau, 64, gold, 1.5f, true);
		for (int i = 0; i < 8; i++) {
			var axis = Vector2.Up.Rotated(i * Mathf.Pi / 4);
			var tip = center + axis * (i % 2 == 0 ? 23 : 13);
			var edge = axis.Orthogonal() * 4;
			control.DrawColoredPolygon([center, center + edge, tip], gold);
			control.DrawColoredPolygon([center, center - edge, tip], new Color("ad8149"));
		}
	}
}
