using Godot;
using System;

// Both empire lists keep their filters and close button in reach. Only the
// visible slice of the scrolling body needs controls or portrait textures.
public partial class TouchListMenu : RightClickMenu {
	private readonly ScrollContainer scroll;
	private readonly Control body = new() { MouseFilter = MouseFilterEnum.Pass };
	private readonly ButtonGroup tabs = new();
	protected Action RefreshRows { get; private set; }
	protected readonly HBoxContainer footer;
	private int rowCount;
	private int rowHeight;
	protected int Offset => scroll.ScrollVertical;

	protected TouchListMenu(Game game) : base(game, pinActions: true) {
		scroll = GetParent<ScrollContainer>();
		scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
		AddChild(body);
		footer = NewBar(1);
		var close = Command(footer, Tr("Close"), CloseAndDelete);
		close.AddThemeColorOverride("font_color", new Color("075fa1"));
	}

	protected Button Command(Container bar, string text, Action action) {
		var button = AddItem(text, action, parent: bar);
		button.CustomMinimumSize = new Vector2(0, 46);
		button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		button.Alignment = HorizontalAlignment.Center;
		button.AddThemeStyleboxOverride("disabled", button.GetThemeStylebox("normal"));
		button.AddThemeColorOverride("font_disabled_color", new Color("827860"));
		return button;
	}

	protected HBoxContainer NewBar(int index) {
		var bar = new HBoxContainer();
		bar.AddThemeConstantOverride("separation", 1);
		fixedActions.AddChild(bar);
		fixedActions.MoveChild(bar, index);
		return bar;
	}

	protected void AddTab(HBoxContainer bar, string label, int count, bool active, Action select) {
		var tab = AddItem($"{label} {count}", select, parent: bar);
		tab.ToggleMode = true;
		tab.ButtonGroup = tabs;
		tab.SetPressedNoSignal(active);
		tab.CustomMinimumSize = new Vector2(0, 46);
		tab.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		tab.Alignment = HorizontalAlignment.Center;
		tab.Disabled = count == 0;
		tab.AddThemeFontSizeOverride("font_size", 14);
		tab.AddThemeStyleboxOverride("hover_pressed", tab.GetThemeStylebox("pressed"));
		tab.AddThemeStyleboxOverride("disabled", tab.GetThemeStylebox("normal"));
		tab.AddThemeColorOverride("font_disabled_color", new Color("827860"));
	}

	protected void BuildRows(int capacity, int width, int height, Func<Control, Action<int>> create) {
		rowHeight = height;
		int poolSize = Math.Min(capacity, Mathf.CeilToInt(GetViewportRect().Size.Y / height) + 2);
		for (int i = 0; i < poolSize; i++) {
			int slot = i;
			var line = new Control { Size = new Vector2(width, height), MouseFilter = MouseFilterEnum.Pass };
			body.AddChild(line);
			var bind = create(line);
			RefreshRows += () => {
				int first = Offset / height;
				int index = first + Mathf.PosMod(slot - first, poolSize);
				line.Visible = index < rowCount;
				if (!line.Visible) return;
				line.Position = new Vector2(0, index * height);
				bind(index);
			};
		}
		body.CustomMinimumSize = new Vector2(width, 0);
		scroll.GetVScrollBar().ValueChanged += _ => RefreshRows();
	}

	protected void ShowRows(int count, int offset = 0) {
		// Marking a passenger or toggling a ship keeps the same viewport.
		// Avoid recycling every visible row twice via a trip to the top.
		bool keepOffset = rowCount == count && offset == Offset;
		rowCount = count;
		body.CustomMinimumSize = new Vector2(body.CustomMinimumSize.X, count * rowHeight);
		if (!keepOffset) scroll.ScrollVertical = 0;
		RefreshRows(); // Different filters can have the same number of rows.
		Open(Visible ? position : new Vector2(16, GetViewportRect().Size.Y));
		if (!keepOffset && offset > 0) scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, offset);
	}
}
