using Godot;
using C7GameData;
using C7Engine;
using System.Collections.Generic;
using static C7Engine.MsgChooseResearch;
using static Localization;

public partial class ScienceSelection : Popup {
	Player player;
	List<Tech> options = new();
	bool claimingFreeTech;
	OptionButton optionButton;

	public ScienceSelection(Player player, bool claimingFreeTech = false) {
		alignment = BoxContainer.AlignmentMode.Center;
		margins = new Margins(top: 6);
		SizeFlagsVertical = SizeFlags.ShrinkBegin;
		this.player = player;
		this.claimingFreeTech = claimingFreeTech;
	}

	public override void _Ready() {
		base._Ready();

		const int width = 398;
		const int height = 340;
		const int portraitHeight = 110;

		TextureRect advisorHead = new();
		advisorHead.Texture = AdvisorHead.GetPopupImage(AdvisorHead.Advisor.Domestic, AdvisorHead.Mood.Happy, player.EraIndex());
		advisorHead.Position = new(width - advisorHead.Texture.GetWidth() - 15, portraitHeight - advisorHead.Texture.GetHeight());
		AddChild(advisorHead);

		AddTexture(width, height);
		AddBackground(width, height - portraitHeight, portraitHeight);
		var title = new Label {
			Text = Tr("Domestic Advisor"), HorizontalAlignment = HorizontalAlignment.Center,
			Position = new(0, portraitHeight + 5), Size = new(width, 32)
		};
		title.AddThemeFontSizeOverride("font_size", 21);
		AddChild(title);

		Label messageLabel = new();
		messageLabel.Text = claimingFreeTech
			? Tr("You have earned a free advance. Choose a technology:")
			: Tr("What shall we explore now?");
		messageLabel.Position = new(28, 161);
		messageLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		messageLabel.AddThemeFontSizeOverride("font_size", 15);
		messageLabel.AddThemeConstantOverride("line_spacing", 0);
		AddChild(messageLabel);
		messageLabel.Size = new(width - 56, 44);

		AddTechnologyPicker(width - 56);

		AddButton(Tr("OK"), 238, () => Choose(SelectedTech));
		AddButton(Tr("What's the big picture?"), 264, () => {
			if (claimingFreeTech) {
				// The selection dialog is freed before the advisor closes.
				var fallback = SelectedTech;
				GetParent<PopupOverlay>().SetAdvisorCloseAction(() => ClaimFreeTechFromCurrentResearch(fallback));
			}
			new MsgShowScienceAdvisor().send();
			GetParent().EmitSignal(PopupOverlay.SignalName.HidePopup);
		});

		AddConfirmButton(new Vector2(width - 62, height - 47), () => Choose(SelectedTech));
	}

	private void AddTechnologyPicker(int maxWidth) {
		optionButton = new OptionButton {
			Position = new(28, 209), FitToLongestItem = false, ClipText = true,
			MouseDefaultCursorShape = CursorShape.PointingHand
		};
		AddChild(optionButton);
		var field = new StyleBoxFlat { BgColor = new("e3dbc1"), BorderColor = new("827451") };
		field.SetBorderWidthAll(1);
		field.SetContentMarginAll(3);
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
			optionButton.AddThemeStyleboxOverride(state, field);
		// The link draws the caption. Keep the native dropdown, including
		// its keyboard navigation and the full labels in the choices list.
		foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
			optionButton.AddThemeColorOverride(state, Colors.Transparent);
		// Keep the arrow distinct from the help link on the light background.
		optionButton.Draw += () => {
			float x = optionButton.Size.X - 12;
			float y = optionButton.Size.Y / 2;
			optionButton.DrawRect(new Rect2(x - 10, y - 10, 20, 20), new Color("72694f"));
			optionButton.DrawColoredPolygon([new(x - 7, y - 3), new(x + 7, y - 3), new(x, y + 4)], new Color("fff3cf"));
		};
		PopupMenu popup = optionButton.GetPopup();
		popup.AddThemeStyleboxOverride("panel", field);
		popup.AddThemeStyleboxOverride("hover", new StyleBoxFlat { BgColor = new("fff6d8") });
		popup.AddThemeColorOverride("font_color", new Color("281e12"));
		popup.AddThemeColorOverride("font_hover_color", new Color("0739ac"));
		popup.AddThemeFontSizeOverride("font_size", 15);

		EngineStorage.ReadGameData((GameData gameData) => {
			// first suggest the next item in the queue
			if (player.ResearchQueue.Count > 0) {
				AddItem(gameData, player.ResearchQueue.Peek(), optionButton);
			}
			// then the rest
			foreach (Tech tech in player.GetAvailableTechsToResearch(gameData.techs)) {
				if (!options.Contains(tech)) {
					AddItem(gameData, tech, optionButton);
				}
			}

			for (int i = 0; i < popup.ItemCount; ++i) {
				popup.SetItemAsRadioCheckable(i, false);
				popup.SetItemAsCheckable(i, false);
			}
		});

		var link = new LinkButton {
			Name = "Technology", Position = new(5, 2), MouseFilter = MouseFilterEnum.Stop,
			MouseDefaultCursorShape = CursorShape.PointingHand, Underline = LinkButton.UnderlineMode.Always,
		};
		optionButton.AddChild(link);
		link.AddThemeColorOverride("font_color", new Color("163bbd"));
		link.AddThemeColorOverride("font_focus_color", new Color("163bbd"));
		link.AddThemeColorOverride("font_hover_color", new Color("99440b"));
		link.Pressed += () => GetParent<PopupOverlay>().ShowTechnology(SelectedTech);

		void UpdateLink(long index) {
			link.Text = index < 0 ? "" : optionButton.GetItemText((int)index);
			link.TooltipText = link.Text + "\n" + Tr("What does this technology unlock?");
			var font = link.GetThemeFont("font");
			int size = 15;
			while (size > 10 && font.GetStringSize(link.Text, fontSize: size).X > maxWidth - 32) --size;
			link.AddThemeFontSizeOverride("font_size", size);
			link.ResetSize();
			optionButton.Size = new(Mathf.Clamp(link.Size.X + 32, 206, maxWidth), 26);
			link.Position = new(5, Mathf.Floor((optionButton.Size.Y - link.Size.Y) / 2));
		}
		optionButton.ItemSelected += UpdateLink;
		UpdateLink(optionButton.Selected);
	}

	private void AddItem(GameData gameData, Tech tech, OptionButton optionButton) {
		if (claimingFreeTech) {
			optionButton.AddItem(TrName(tech.Name));
		} else {
			int turns = player.EstimateTurnsToResearch(gameData, tech);
			optionButton.AddItem(turns == int.MaxValue
				? TrFormat("{0} (-- turns)", TrName(tech.Name))
				: TrPlural("{1} ({0} turn)", "{1} ({0} turns)", turns, TrName(tech.Name)));
		}
		options.Add(tech);
	}

	private void Choose(Tech tech) {
		if (tech == null) {
			return;
		}
		if (claimingFreeTech) {
			new MsgClaimFreeTech(tech).send();
		} else {
			new MsgChooseResearch(tech, AdvisorState.DontShow).send();
		}
		GetParent().EmitSignal(PopupOverlay.SignalName.HidePopup);
	}

	// Spends the free advance on the queued tech, matching Civ3.
	private void ClaimFreeTechFromCurrentResearch(Tech fallback) {
		Tech selected = player.ResearchQueue.Count > 0 ? player.ResearchQueue.Peek() : fallback;
		if (selected != null) {
			new MsgClaimFreeTech(selected).send();
		}
	}

	private Tech SelectedTech {
		get {
			int selected = optionButton.Selected;
			if (selected < 0 || selected >= options.Count) {
				return null;
			}
			return options[selected];
		}
	}
}
