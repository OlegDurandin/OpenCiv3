using System;
using System.Collections.Generic;
using System.Linq;
using C7Engine;
using C7GameData;
using Godot;
using Resource = C7GameData.Resource;
using static Localization;

// The things one side of a deal could put on the table, each with a key used
// by the deal screen's trees.
public class TradeItems {
	public const string GoldKey = "gold";
	public const string GoldPerTurnKey = "gpt";
	public const string WorldMapKey = "map:world";
	public const string TerritoryMapKey = "map:territory";

	public readonly int gold;
	public readonly int maxGoldPerTurn;
	public readonly List<Tech> techs;
	public readonly List<Resource> luxuries;
	public readonly List<Resource> strategics;
	public readonly bool worldMap;
	public readonly bool territoryMap;
	public readonly List<Player> contacts;

	public TradeItems(GameData gameData, Player giver, Player receiver, List<Tech> techs) {
		gold = giver.gold;
		maxGoldPerTurn = Trade.MaxGoldPerTurn(giver);
		this.techs = techs;
		List<Resource> resources = Trade.ResourcesFor(gameData, giver, receiver);
		luxuries = resources.Where(r => r.Category == ResourceCategory.LUXURY).ToList();
		strategics = resources.Where(r => r.Category == ResourceCategory.STRATEGIC).ToList();
		worldMap = Trade.CanGiveWorldMap(giver, receiver);
		territoryMap = Trade.CanGiveTerritoryMap(giver, receiver);
		contacts = Trade.ContactsFor(gameData, giver, receiver);
	}

	public static string Key(Tech t) => "tech:" + t.Name;
	public static string Key(Resource r) => "res:" + r.Key;
	public static string Key(Player p) => "contact:" + p.id;

	// Every item but the gold, which the player types in.
	public IEnumerable<string> ItemKeys() {
		return techs.Select(Key)
			.Concat(luxuries.Select(Key))
			.Concat(strategics.Select(Key))
			.Concat(worldMap ? new[] { WorldMapKey } : Array.Empty<string>())
			.Concat(territoryMap ? new[] { TerritoryMapKey } : Array.Empty<string>())
			.Concat(contacts.Select(Key));
	}

	public bool IsIn(TradeOffer offer, string key) {
		return key switch {
			GoldKey => offer.gold.HasValue,
			GoldPerTurnKey => offer.goldPerTurn.HasValue,
			WorldMapKey => offer.worldMap,
			TerritoryMapKey => offer.territoryMap,
			_ => offer.techs.Any(t => Key(t) == key) || offer.resources.Any(r => Key(r) == key)
				|| offer.contacts.Any(p => Key(p) == key),
		};
	}

	public void AddTo(TradeOffer offer, string key) {
		if (IsIn(offer, key)) {
			return;
		}
		switch (key) {
			case WorldMapKey:
				// The world map includes the territory.
				offer.worldMap = true;
				offer.territoryMap = false;
				return;
			case TerritoryMapKey:
				offer.territoryMap = !offer.worldMap;
				return;
		}
		Tech tech = techs.Find(t => Key(t) == key);
		if (tech != null) {
			offer.techs.Add(tech);
		}
		Resource resource = luxuries.Concat(strategics).FirstOrDefault(r => Key(r) == key);
		if (resource != null) {
			offer.resources.Add(resource);
		}
		Player contact = contacts.Find(p => Key(p) == key);
		if (contact != null) {
			offer.contacts.Add(contact);
		}
	}

	public void RemoveFrom(TradeOffer offer, string key) {
		switch (key) {
			case GoldKey:
				offer.gold = null;
				return;
			case GoldPerTurnKey:
				offer.goldPerTurn = null;
				return;
			case WorldMapKey:
				offer.worldMap = false;
				return;
			case TerritoryMapKey:
				offer.territoryMap = false;
				return;
		}
		offer.techs.RemoveAll(t => Key(t) == key);
		offer.resources.RemoveAll(r => Key(r) == key);
		offer.contacts.RemoveAll(p => Key(p) == key);
	}

	// The name of an item in the list of what could be offered.
	public string Label(string key) {
		switch (key) {
			case GoldKey:
				return Tr("Lump sum");
			case GoldPerTurnKey:
				return Tr("Per turn");
			case WorldMapKey:
				return Tr("World Map");
			case TerritoryMapKey:
				return Tr("Territory Map");
		}
		Tech tech = techs.Find(t => Key(t) == key);
		if (tech != null) {
			return TrName(tech.Name);
		}
		Resource resource = luxuries.Concat(strategics).FirstOrDefault(r => Key(r) == key);
		if (resource != null) {
			return TrName(resource.Name);
		}
		Player contact = contacts.Find(p => Key(p) == key);
		return contact != null ? TrName(contact.civilization.name) : key;
	}

	// The name of an item on the table.
	public string OfferLabel(TradeOffer offer, string key) {
		return key switch {
			GoldKey => TrFormat("{0} gold", offer.gold ?? 0),
			GoldPerTurnKey => TrFormat("{0} gold per turn", offer.goldPerTurn ?? 0),
			_ when contacts.Any(p => Key(p) == key) => TrFormat("Contact with {0}", Label(key)),
			_ => Label(key),
		};
	}

	// Asks the player for an amount of gold up to the given maximum.
	public static void AskForGold(Node from, int current, int max, Action<int> onAmount) {
		Diplomacy diplomacy = from.GetParent<DealScreen>().GetParent<Diplomacy>();
		var handleTextInput = (string input) => {
			if (!int.TryParse(input, out int amount)) {
				return;
			}
			if (amount > max || amount <= 0) {
				diplomacy.popupOverlay.ShowPopup(new InformationalPopup(Tr("Insufficient gold")),
					PopupOverlay.PopupCategory.Advisor);
				return;
			}
			onAmount(amount);
		};
		diplomacy.popupOverlay.ShowPopup(new TextDialog(Tr("Enter amount..."), Tr("Gold: "), "" + current,
				BoxContainer.AlignmentMode.Center, handleTextInput),
			PopupOverlay.PopupCategory.Advisor);
	}
}
