using C7Engine;
using C7GameData;
using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using ConvertCiv3Media;
using static Localization;

public partial class TradeOfferUi : Tree {
	TreeItem peaceTreaty;
	Dictionary<TreeItem, string> itemKeys = new();
	TradeOffer currentOffer;
	TradeItems items;

	public TradeOfferUi(Theme fontTheme, TradeItems items, TradeOffer currentOffer, bool requiresPeaceTreaty,
						HorizontalAlignment alignment) {
		this.currentOffer = currentOffer;
		this.items = items;
		this.Columns = 1;
		this.AllowRmbSelect = true;
		TradingTree.ConfigureTreeTheme(this, fontTheme);
		TreeItem root = TradingTree.CreateTreeRoot(this);

		// Match the size of the texture used in the deal screen.
		this.Size = new Vector2(190, 100);

		if (requiresPeaceTreaty) {
			peaceTreaty = this.CreateItem(root);
			peaceTreaty.SetTextAlignment(0, alignment);
			peaceTreaty.SetText(0, Tr("Peace Treaty"));
		}

		// Add tree items for all the possible things that could be traded - we
		// determine whether they're visible based on the current offer in
		// RefreshUiForOffer.
		foreach (string key in new[] { TradeItems.GoldKey, TradeItems.GoldPerTurnKey }.Concat(items.ItemKeys())) {
			TreeItem item = this.CreateItem(root);
			item.SetTextAlignment(0, alignment);
			itemKeys[item] = key;
		}
		TradingTree.FitRows(this, 33);

		RefreshUiForOffer();
	}

	public void HandleClicks(TradeOfferUi other, Action offerUpdated) {
		if (TouchUI.Enabled) TouchUI.TradeTaps(this, SelectItem);
		else ItemMouseSelected += (_, button) => SelectItem(GetSelected(), button == 2);

		void SelectItem(TreeItem ti, bool edit) {
			ti.Deselect(0);

			if (itemKeys.TryGetValue(ti, out string key)) {
				bool isGold = key == TradeItems.GoldKey || key == TradeItems.GoldPerTurnKey;
				if (isGold && (edit || TouchUI.Enabled)) {
					// Allow right clicking the gold amount to change it.
					bool perTurn = key == TradeItems.GoldPerTurnKey;
					int current = (perTurn ? currentOffer.goldPerTurn : currentOffer.gold) ?? 0;
					TradeItems.AskForGold(this, current, perTurn ? items.maxGoldPerTurn : items.gold, gold => {
						if (perTurn) {
							currentOffer.goldPerTurn = gold == 0 ? null : gold;
						} else {
							currentOffer.gold = gold == 0 ? null : gold;
						}
						offerUpdated();
						RefreshUiForOffer();
					}, perTurn);
					if (TouchUI.Enabled) return;
				} else if (items.IsAgreement(key)) {
					// Agreements bind both sides.
					items.RemoveFrom(currentOffer, key);
					other.items.RemoveFrom(other.currentOffer, key);
				} else {
					items.RemoveFrom(currentOffer, key);
				}
			}

			if (ti == peaceTreaty) {
				// If we click the peace treaty off the trading table, remove
				// everything else too.
				if (currentOffer.partOfPeaceTreaty) {
					currentOffer.Clear();
					other.currentOffer.Clear();
				} else {
					currentOffer.partOfPeaceTreaty = true;
				}
			}

			offerUpdated();
			RefreshUiForOffer();
		}
	}

	public void RefreshUiForOffer() {
		foreach ((TreeItem item, string key) in itemKeys) {
			item.Visible = items.IsIn(currentOffer, key);
			if (item.Visible) {
				item.SetText(0, items.OfferLabel(currentOffer, key));
			}
		}

		if (peaceTreaty != null) {
			peaceTreaty.Visible = currentOffer.partOfPeaceTreaty;
		}
	}
}
