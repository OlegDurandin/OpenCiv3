using C7Engine;
using System.Linq;
using C7GameData;
using Godot;
using System;
using System.Collections.Generic;
using ConvertCiv3Media;
using static Localization;

public partial class TradingTree : Tree {
	// The headers by name, to fold the same ones in both trees.
	Dictionary<string, TreeItem> headers = new();
	Dictionary<TreeItem, string> itemKeys = new();
	TreeItem diplomacyHeader;
	TreeItem peaceTreaty;
	// Alliances and embargoes, one per civ, go under a header of their own
	// with only the civ's name: in full their labels don't fit the tree.
	List<TreeItem> agreementGroups = new();

	TradeItems items;
	TradeOffer currentOffer;

	public TradingTree(Theme fontTheme, TradeItems items, TradeOffer currentOffer, bool requiresPeaceTreaty) {
		this.items = items;
		this.currentOffer = currentOffer;
		this.Columns = 1;

		ConfigureTreeTheme(this, fontTheme);
		TreeItem root = CreateTreeRoot(this);

		// Match the size of the texture used in the deal screen.
		this.Size = new Vector2(190, 400);

		// At war only a peace treaty can be signed; at peace, the other
		// agreements.
		List<string> agreementKeys = items.AgreementKeys().ToList();
		if (requiresPeaceTreaty || agreementKeys.Count > 0) {
			diplomacyHeader = this.CreateItem(root);
			diplomacyHeader.SetText(0, Tr("Diplomatic Agreements"));
			diplomacyHeader.Collapsed = !requiresPeaceTreaty;
			headers["diplomacy"] = diplomacyHeader;
		}
		if (requiresPeaceTreaty) {
			peaceTreaty = this.CreateItem(diplomacyHeader);
			peaceTreaty.SetText(0, Tr("Peace Treaty"));
		} else {
			foreach (string key in agreementKeys.Where(k => items.AgreementTarget(k) == null)) {
				AddItem(diplomacyHeader, key);
			}
			AddAgreementGroup("alliances", Tr("Alliance against"), items.AllianceKeys());
			AddAgreementGroup("embargoes", Tr("Embargo against"), items.EmbargoKeys());
		}

		TreeItem goldHeader = AddHeader(root, "gold", TrFormat("Gold ({0} in treasury)", items.gold));
		AddItem(goldHeader, TradeItems.GoldKey);
		if (items.maxGoldPerTurn > 0) {
			AddItem(goldHeader, TradeItems.GoldPerTurnKey);
		}

		AddSection(root, "techs", Tr("Technology"), items.techs.Select(TradeItems.Key));
		AddSection(root, "luxuries", Tr("Luxuries"), items.luxuries.Select(TradeItems.Key));
		AddSection(root, "strategics", Tr("Strategic Resources"), items.strategics.Select(TradeItems.Key));
		AddSection(root, "cities", Tr("Cities"), items.cities.Select(TradeItems.Key));
		AddSection(root, "workers", Tr("Workers"), items.workers.Select(TradeItems.Key));
		List<string> maps = new();
		if (items.worldMap) {
			maps.Add(TradeItems.WorldMapKey);
		}
		if (items.territoryMap) {
			maps.Add(TradeItems.TerritoryMapKey);
		}
		AddSection(root, "maps", Tr("Maps"), maps);
		AddSection(root, "contacts", Tr("Communications"), items.contacts.Select(TradeItems.Key));
		FitRows(this, 44);

		RefreshUiForOffer();
	}

	private TreeItem AddHeader(TreeItem root, string name, string text) {
		TreeItem header = this.CreateItem(root);
		header.SetText(0, text);
		header.Collapsed = true;
		headers[name] = header;
		return header;
	}

	private void AddItem(TreeItem header, string key, string text = null) {
		TreeItem item = this.CreateItem(header);
		item.SetText(0, text ?? items.Label(key));
		item.SetTooltipText(0, items.Label(key));
		itemKeys[item] = key;
	}

	private void AddAgreementGroup(string name, string text, IEnumerable<string> keys) {
		List<string> list = keys.ToList();
		if (list.Count == 0) {
			return;
		}
		TreeItem group = this.CreateItem(diplomacyHeader);
		group.SetText(0, text);
		group.Collapsed = true;
		headers[name] = group;
		agreementGroups.Add(group);
		foreach (string key in list) {
			AddItem(group, key, TrName(items.AgreementTarget(key).civilization.name));
		}
	}

	// A header with its items, if there are any.
	private void AddSection(TreeItem root, string name, string text, IEnumerable<string> keys) {
		List<string> list = keys.ToList();
		if (list.Count == 0) {
			return;
		}
		TreeItem header = AddHeader(root, name, text);
		foreach (string key in list) {
			AddItem(header, key);
		}
	}

	// Rows for a finger. The offers' box is only 100 high, so its rows are lower.
	internal static void FitRows(Tree tree, int height) {
		if (!TouchUI.Enabled) return;
		void Fit(TreeItem item) {
			item.CustomMinimumHeight = height;
			foreach (TreeItem child in item.GetChildren()) Fit(child);
		}
		foreach (TreeItem item in tree.GetRoot().GetChildren()) Fit(item);
	}

	public void HandleClicks(TradingTree other, Action offerUpdated) {
		if (TouchUI.Enabled) TouchUI.TradeTaps(this, (item, _) => SelectItem(item));
		else ItemSelected += () => SelectItem(GetSelected());

		void SelectItem(TreeItem ti) {

			// Implement header collapsing.
			ti.Collapsed = !ti.Collapsed;
			ti.Deselect(0);

			// Ensure that we are synced with the folding of the other tree.
			foreach ((string name, TreeItem header) in headers) {
				if (ti == header && other.headers.TryGetValue(name, out TreeItem theirs)) {
					theirs.Collapsed = header.Collapsed;
				}
			}

			// Expanding a section or opening the keypad doesn't change the offer.
			if (TouchUI.Enabled && ti != peaceTreaty && !itemKeys.ContainsKey(ti)) return;
			if (ti == peaceTreaty) {
				currentOffer.partOfPeaceTreaty = true;
				other.currentOffer.partOfPeaceTreaty = true;
			}

			if (itemKeys.TryGetValue(ti, out string key)) {
				// Allow user input for gold amounts.
				if (key == TradeItems.GoldKey) {
					TradeItems.AskForGold(this, 0, items.gold, gold => {
						currentOffer.gold = gold;
						offerUpdated();
						RefreshUiForOffer();
					});
					if (TouchUI.Enabled) return;
				} else if (key == TradeItems.GoldPerTurnKey) {
					TradeItems.AskForGold(this, 0, items.maxGoldPerTurn, gold => {
						currentOffer.goldPerTurn = gold;
						offerUpdated();
						RefreshUiForOffer();
					}, perTurn: true);
					if (TouchUI.Enabled) return;
				} else if (items.IsAgreement(key)) {
					// Agreements bind both sides.
					items.AddTo(currentOffer, key);
					other.items.AddTo(other.currentOffer, key);
				} else {
					items.AddTo(currentOffer, key);
				}
			}

			offerUpdated();
			RefreshUiForOffer();
		}
	}

	public void RefreshUiForOffer() {
		bool needsPeaceTreaty = peaceTreaty != null && !currentOffer.partOfPeaceTreaty;

		foreach ((string name, TreeItem header) in headers) {
			header.Visible = name == "diplomacy" ? needsPeaceTreaty || peaceTreaty == null : !needsPeaceTreaty;
		}
		if (peaceTreaty != null) {
			peaceTreaty.Visible = needsPeaceTreaty;
		}
		foreach ((TreeItem item, string key) in itemKeys) {
			item.Visible = !items.IsIn(currentOffer, key);
		}
		foreach (TreeItem group in agreementGroups) {
			group.Visible = !needsPeaceTreaty && group.GetChildren().Any(c => c.Visible);
		}
	}

	public static TreeItem CreateTreeRoot(Tree tree) {
		// All trees have one root, but we don't want a single root, so hide it.
		TreeItem root = tree.CreateItem();
		tree.HideRoot = true;
		tree.HideFolding = true;

		return root;
	}

	// The central styling for the trading tree and trade offer ui trees.
	public static void ConfigureTreeTheme(Tree tree, Theme fontTheme) {
		// Configure the tree to look like we expect it to in civ - a transparent
		// background with no lines between items.
		Color transparent = new Color(0, 0, 0, 0);
		tree.Theme = fontTheme;
		StyleBoxFlat styleBox = (StyleBoxFlat)tree.GetThemeStylebox("bg", "Tree");
		styleBox.BgColor = transparent;
		styleBox.BorderWidthLeft = 0;
		styleBox.BorderWidthRight = 0;
		styleBox.BorderWidthTop = 0;
		styleBox.BorderWidthBottom = 0;
		tree.AddThemeStyleboxOverride("panel", styleBox);
		tree.AddThemeStyleboxOverride("focus", styleBox);
		tree.AddThemeColorOverride("font_color", Colors.Black);
		tree.AddThemeColorOverride("children_hl_line_color", transparent);
		tree.AddThemeColorOverride("parent_hl_line_color", transparent);
		tree.AddThemeColorOverride("relationship_line_color", transparent);
		tree.AddThemeColorOverride("guide_color", transparent);
		tree.AddThemeConstantOverride("v_separation", 1);
	}
}
