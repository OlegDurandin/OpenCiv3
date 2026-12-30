using System.Linq;
using System.Threading.Tasks;
using C7Engine;
using C7Engine.AI;
using C7GameData;
using C7GameData.Save;
using EngineTests.Utils;
using Xunit;
using Mode = TouchProductionBatch.Mode;
using Block = TouchProductionBatch.Block;

namespace EngineTests.GameData;

public class CityOrdersTest : IClassFixture<SaveGameFixture>, System.IDisposable {
	private readonly SaveGameFixture fixture;
	private readonly C7GameData.GameData game;
	private readonly Player player;
	private readonly City city;
	private readonly UnitPrototype warrior;
	private readonly Building improvement;
	private readonly Tile target;

	public CityOrdersTest(SaveGameFixture fixture) {
		this.fixture = fixture;
		game = fixture.saveGame.Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(game);
		player = game.players.Single(p => p.isHuman);
		Tile home = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
			&& t.neighbors.Values.Any(n => Tile.IsTileValid(n) && n.IsLand() && !n.unitsOnTile.Any()));
		city = CityInteractions.BuildCity(home, player, "Home");
		target = home.neighbors.Values.First(t => Tile.IsTileValid(t) && t.IsLand() && !t.unitsOnTile.Any());
		warrior = game.unitPrototypes.Single(u => u.name == "Warrior");
		player.knownTechs.Add(game.Buildings.Single(b => b.name == "Granary").requiredTech.id);
		improvement = city.ListProductionOptions(game).OfType<Building>().Single(b => b.name == "Granary");
		city.SetItemBeingProduced(warrior);
		EngineStorage.messagesToUI.Clear();
	}

	public void Dispose() => EngineStorage.messagesToUI.Clear();

	[Fact]
	public void PendingOnlyCanCopyReplaceAndClearWithoutSpendingShields() {
		city.SetStoredShields(4);
		city.QueueProduction(game, warrior);
		var source = OtherCity();
		source.SetItemBeingProduced(improvement);
		Assert.True(source.QueueProduction(game, warrior));
		var orders = TouchProductionBatch.Current(source).Select(ProductionOrder.From).ToArray();
		var batch = new TouchProductionBatch(game, player, [city, source], orders, Mode.Pending);
		Assert.Equal(Block.Duplicate, batch.Rows[1].Reason);
		Assert.Equal(1, batch.Apply(game, player));
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Equal(new IProducible[] { improvement, warrior }, city.ProductionQueue);
		Assert.Equal(Block.Unchanged, new TouchProductionBatch(game, player, [city], orders, Mode.Pending).Rows[0].Reason);
		var clear = new TouchProductionBatch(game, player, [city, source], [], Mode.Pending);
		source.QueueProduction(game, warrior);
		Assert.Equal(1, clear.Apply(game, player));
		Assert.Empty(city.ProductionQueue);
		Assert.Equal(2, source.ProductionQueue.Count);
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Equal(4, city.shieldsStored);
	}

	[Fact]
	public void PendingOnlyRejectsAnInvalidPlanBeforeClearingAnything() {
		city.QueueProduction(game, improvement);
		var unit = ProductionOrder.From(warrior);
		Assert.Equal(0, new TouchProductionBatch(game, player, [city], [unit, new(ProducibleType.UNIT, "Missing")], Mode.Pending).Apply(game, player));
		Assert.Same(improvement, Assert.Single(city.ProductionQueue));
		var wealth = game.Inflows.First();
		city.SetItemBeingProduced(wealth);
		var batch = new TouchProductionBatch(game, player, [city], [unit], Mode.Pending);
		Assert.Equal(Block.Continuous, batch.Rows[0].Reason);
		Assert.Equal(0, batch.Apply(game, player));
		Assert.Same(wealth, city.itemBeingProduced);
	}

	[Fact]
	public void DragMovesTheChosenResidentAndRejectsChangedAssignments() {
		city.SetGovernor(game, GovernorFocus.Growth);
		var resident = Assert.Single(city.residents);
		var from = resident.tileWorked;
		var free = city.GetWorkableTiles().First(t => t != from);
		var plan = TouchCitizen.Pick(player, city, from);
		Assert.NotNull(plan);
		Assert.False(plan.Move(game, player, city.location));
		Assert.False(plan.Move(game, game.players.First(p => p != player), free));
		resident.isResisting = true;
		Assert.False(plan.Move(game, player, free));
		resident.isResisting = false;
		free.personWorkingTile = new CityResident();
		Assert.False(plan.Move(game, player, free));
		free.personWorkingTile = null;
		Assert.Equal(GovernorFocus.Growth, city.Governor);
		Assert.True(plan.Move(game, player, free));
		Assert.Null(from.personWorkingTile);
		Assert.Same(resident, free.personWorkingTile);
		Assert.Same(free, resident.tileWorked);
		Assert.Equal(GovernorFocus.Manual, city.Governor);
		Assert.False(plan.Move(game, player, from));
	}

	[Fact]
	public void PortraitOrdersChangeOnlyTheChosenResidentAndRejectStaleTiles() {
		city.SetGovernor(game, GovernorFocus.Growth);
		var worker = Assert.Single(city.residents);
		Tile from = worker.tileWorked;
		var assignment = TouchCitizen.Pick(player, city, from);
		var roles = player.GetKnownSpecialists(game);
		Assert.False(assignment.Specialize(game, player, worker.citizenType));
		Assert.False(assignment.Specialize(game, player, new CitizenType()));
		Assert.False(assignment.Specialize(game, game.players.First(p => p != player), roles[0]));
		Assert.Equal(GovernorFocus.Growth, city.Governor);
		Assert.True(assignment.Specialize(game, player, roles[1]));
		Assert.Same(roles[1], worker.citizenType);
		Assert.Null(from.personWorkingTile);
		Assert.Same(Tile.NONE, worker.tileWorked);
		Assert.False(assignment.Specialize(game, player, roles[0]));

		var specialist = new TouchCitizen(city, worker, Tile.NONE);
		var other = new CityResident { city = city, citizenType = roles[0] };
		city.residents.Insert(0, other);
		Assert.True(specialist.Specialize(game, player, roles[0]));
		worker.isResisting = true;
		Assert.False(specialist.Specialize(game, player, roles[1]));
		Assert.False(specialist.Move(game, player, from));
		worker.isResisting = false;
		Assert.True(specialist.Move(game, player, from));
		Assert.Same(worker, from.personWorkingTile);
		Assert.True(worker.IsLaborer);
		Assert.Same(Tile.NONE, other.tileWorked);
		Assert.False(other.IsLaborer);
		Assert.Equal(GovernorFocus.Manual, city.Governor);
	}

	private void Finish() {
		city.SetStoredShields(player.ShieldCost(city.itemBeingProduced));
		city.HandleCityProduction(game);
	}

	private City OtherCity() {
		Tile tile = game.map.tiles.First(t => t.IsLand() && t.IsAllowCities() && !t.unitsOnTile.Any()
			&& t.continent == city.location.continent && t.DistanceTo(city.location) >= 5);
		return CityInteractions.BuildCity(tile, player, "Outpost");
	}

	[Fact]
	public void BatchPreviewLeavesCitiesUntouchedAndOnlyAppliesOnce() {
		var other = OtherCity();
		other.SetItemBeingProduced(game.Inflows.First());
		city.SetStoredShields(4);
		var order = ProductionOrder.From(warrior);
		var preview = new TouchProductionBatch(game, player, [city, other, city], [order, order], Mode.Append);
		Assert.Empty(city.ProductionQueue);
		Assert.Equal(Block.Continuous, preview.Rows[1].Reason);
		Assert.Equal(1, preview.Apply(game, player));
		Assert.Equal(0, preview.Apply(game, player));
		Assert.Equal(new IProducible[] { warrior, warrior }, city.ProductionQueue);
		Assert.Equal(4, city.shieldsStored);
		Assert.IsType<Inflow>(other.itemBeingProduced);
		Assert.Empty(other.ProductionQueue);
	}

	[Fact]
	public void InvalidTemplatesNeverEraseOrPartiallyAppendOrders() {
		Assert.True(city.QueueProduction(game, improvement));
		var build = ProductionOrder.From(improvement);
		var unit = ProductionOrder.From(warrior);
		void Reject(Mode mode, Block reason, params ProductionOrder[] plan) {
			var preview = new TouchProductionBatch(game, player, [city], plan, mode);
			Assert.Equal(reason, Assert.Single(preview.Rows).Reason);
			Assert.Equal(0, preview.Apply(game, player));
			Assert.Same(warrior, city.itemBeingProduced);
			Assert.Same(improvement, Assert.Single(city.ProductionQueue));
		}
		Reject(Mode.Append, Block.Duplicate, unit, build);
		Reject(Mode.Replace, Block.Duplicate, build, unit, build);
		Reject(Mode.Replace, Block.Continuous, ProductionOrder.From(game.Inflows.First()), unit);
		Reject(Mode.Replace, Block.Unavailable, unit, new ProductionOrder(ProducibleType.BUILDING, "Missing"));
		Reject(Mode.Append, Block.Unavailable, unit, new ProductionOrder(ProducibleType.BUILDING, warrior.name));
	}

	[Fact]
	public void BatchRechecksOwnershipTurnEligibilityAndExactQueueAtConfirmation() {
		var other = OtherCity();
		other.SetItemBeingProduced(warrior);
		var order = ProductionOrder.From(improvement);
		TouchProductionBatch Preview() => new(game, player, [city, other], [order], Mode.Now);
		var preview = Preview();
		Assert.True(city.QueueProduction(game, warrior));
		player.cities.Remove(other);
		Assert.Equal(0, preview.Apply(game, player));
		player.cities.Add(other);
		preview = Preview();
		player.knownTechs.Remove(improvement.requiredTech.id);
		Assert.Equal(0, preview.Apply(game, player));
		player.knownTechs.Add(improvement.requiredTech.id);
		preview = Preview();
		game.turn++;
		Assert.Equal(0, preview.Apply(game, player));
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Same(warrior, other.itemBeingProduced);
	}

	[Fact]
	public void NewlyEligibleCityMustNotBeAddedAfterPreview() {
		player.knownTechs.Remove(improvement.requiredTech.id);
		var preview = new TouchProductionBatch(game, player, [city], [ProductionOrder.From(improvement)], Mode.Now);
		Assert.Equal(Block.Unavailable, Assert.Single(preview.Rows).Reason);
		player.knownTechs.Add(improvement.requiredTech.id);
		Assert.Contains(improvement, city.ListProductionOptions(game));
		Assert.Equal(0, preview.Apply(game, player));
		Assert.Same(warrior, city.itemBeingProduced);
	}

	[Fact]
	public void ContinuousProductionOnlyClearsOrdersWhenExplicitlyStarted() {
		var wealth = game.Inflows.First();
		Assert.True(city.QueueProduction(game, improvement));
		var order = ProductionOrder.From(wealth);
		Assert.Equal(1, new TouchProductionBatch(game, player, [city], [order], Mode.Append).Apply(game, player));
		Assert.Equal(new IProducible[] { improvement, wealth }, city.ProductionQueue);
		var blocked = new TouchProductionBatch(game, player, [city], [ProductionOrder.From(warrior)], Mode.Append);
		Assert.Equal(Block.Continuous, Assert.Single(blocked.Rows).Reason);
		Assert.Equal(0, blocked.Apply(game, player));
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Equal(1, new TouchProductionBatch(game, player, [city], [order], Mode.Now).Apply(game, player));
		Assert.Same(wealth, city.itemBeingProduced);
		Assert.Empty(city.ProductionQueue);
	}

	[Fact]
	public void BuildNowKeepsUnrelatedOrdersAndReplacementCopiesTheWholePlan() {
		Assert.True(city.QueueProduction(game, improvement));
		Assert.True(city.QueueProduction(game, warrior));
		city.SaveProductionPlan();
		var plan = player.productionPlan.ToArray();
		var now = new TouchProductionBatch(game, player, [city], [ProductionOrder.From(improvement)], Mode.Now);
		Assert.Equal(1, now.Apply(game, player));
		Assert.Same(improvement, city.itemBeingProduced);
		Assert.Same(warrior, Assert.Single(city.ProductionQueue));
		var other = OtherCity();
		other.SetItemBeingProduced(game.Inflows.First());
		var replace = new TouchProductionBatch(game, player, [city, other], plan, Mode.Replace);
		Assert.Equal(2, replace.Apply(game, player));
		Assert.Equal(plan, TouchProductionBatch.Current(other).Select(ProductionOrder.From));
		Assert.Equal(plan, TouchProductionBatch.Current(city).Select(ProductionOrder.From));
		Assert.Equal(plan, player.productionPlan);
	}

	[Fact]
	public void ExclusiveProjectsCannotBeAssignedAcrossCities() {
		var other = OtherCity();
		improvement.isSmallWonder = true;
		var plan = new[] { ProductionOrder.From(improvement) };
		var batch = new TouchProductionBatch(game, player, [city, other], plan, Mode.Now);
		Assert.All(batch.Rows, row => Assert.Equal(Block.Exclusive, row.Reason));
		Assert.Equal(0, batch.Apply(game, player));
		Assert.Equal(1, new TouchProductionBatch(game, player, [city], plan, Mode.Append).Apply(game, player));
		Assert.Equal(0, new TouchProductionBatch(game, player, [other], plan, Mode.Now).Apply(game, player));
	}

	[Fact]
	public void LocalTemplatesRoundTripUnicodeAndIgnoreDamagedSlots() {
		string path = System.IO.Path.GetTempFileName();
		try {
			var plan = new TouchProductionTemplate("Москва", [ProductionOrder.From(warrior), ProductionOrder.From(improvement)]);
			Assert.True(plan.Write(path));
			var read = TouchProductionTemplate.Read(path);
			Assert.Equal(plan.City, read.City);
			Assert.Equal(plan.Orders, read.Orders);
			System.IO.File.WriteAllText(path, "{");
			Assert.Null(TouchProductionTemplate.Read(path));
		} finally {
			System.IO.File.Delete(path);
		}
	}

	[Fact]
	public void TouchCityListReportsForecastAndPendingOrdersWithoutEditingThem() {
		city.SetStoredShields(player.ShieldCost(warrior) - 1);
		Assert.True(new TouchCityStatus(game, city).Matches(TouchCityStatus.Filter.EmptyQueue));
		Assert.True(city.QueueProduction(game, improvement));
		var row = new TouchCityStatus(game, city);
		Assert.Equal(city.TurnsUntilGrowth(), row.GrowthTurns);
		Assert.Equal(1, row.ProductionTurns);
		Assert.False(row.Matches(TouchCityStatus.Filter.EmptyQueue));
		Assert.Equal(1, row.Queued);
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Same(improvement, Assert.Single(city.ProductionQueue));
		Assert.Equal(player.ShieldCost(warrior) - 1, city.shieldsStored);
		city.SetItemBeingProduced(game.Inflows.First());
		var wealth = new TouchCityStatus(game, city);
		Assert.False(wealth.Matches(TouchCityStatus.Filter.EmptyQueue));
		Assert.Null(wealth.ProductionTurns);
	}

	[Fact]
	public void UnrestForecastCountsOnlyWorkersAndNeverStartsOrEndsDisorder() {
		var person = Assert.Single(city.residents);
		person.mood = CityResident.Mood.Unhappy;
		var status = new TouchCityStatus(game, city);
		Assert.True(status.DisorderRisk);
		Assert.True(status.Matches(TouchCityStatus.Filter.Trouble));
		Assert.False(city.isInCivilDisorder);

		var other = new CityResident { city = city, citizenType = person.citizenType, mood = CityResident.Mood.Happy };
		city.residents.Add(other);
		Assert.False(new TouchCityStatus(game, city).DisorderRisk);
		other.isResisting = true;
		Assert.True(new TouchCityStatus(game, city).DisorderRisk);
		other.isResisting = false;
		other.citizenType = player.GetKnownSpecialists(game).First();
		Assert.True(new TouchCityStatus(game, city).DisorderRisk);

		person.mood = CityResident.Mood.Content;
		city.isInCivilDisorder = true;
		status = new TouchCityStatus(game, city);
		Assert.False(status.DisorderRisk);
		Assert.True(status.Disorder);
		Assert.True(city.isInCivilDisorder);
	}

	[Fact]
	public void TouchCityListFlagsDisorderResistanceAndHunger() {
		city.isInCivilDisorder = true;
		var row = new TouchCityStatus(game, city);
		Assert.True(row.Matches(TouchCityStatus.Filter.Trouble));
		Assert.Null(row.ProductionTurns);
		Assert.True(city.isInCivilDisorder);
		city.isInCivilDisorder = false;
		city.residents[0].isResisting = true;
		Assert.True(new TouchCityStatus(game, city).Matches(TouchCityStatus.Filter.Trouble));
		city.residents[0].isResisting = false;
		for (int i = 0; i < 5; i++) city.residents.Add(new CityResident { city = city });
		row = new TouchCityStatus(game, city);
		Assert.Equal(TouchCityStatus.Growth.Hunger, row.GrowthState);
		Assert.True(row.Matches(TouchCityStatus.Filter.Trouble));
	}

	[Fact]
	public void TouchCityListIdentifiesHospitalLimitEvenWithFoodStored() {
		while (city.residents.Count < game.rules.MaximumLevel2CitySize)
			city.residents.Add(new CityResident { city = city, isResisting = true });
		city.foodStored = city.FoodNeededToGrow();
		city.residents[0].isResisting = true;
		var row = new TouchCityStatus(game, city);
		Assert.Equal(TouchCityStatus.Growth.Hospital, row.GrowthState);
		Assert.True(row.Matches(TouchCityStatus.Filter.GrowthLimit));
	}

	[Fact]
	public void ManualAssignmentsFreeAndReuseTheResidentAndCenterRestoresLabor() {
		city.SetGovernor(game, GovernorFocus.Production);
		var worker = Assert.Single(city.residents);
		Tile tile = worker.tileWorked;
		Assert.True(city.TryAssignCitizen(game, player, tile));
		Assert.Equal(GovernorFocus.Manual, city.Governor);
		Assert.Null(tile.personWorkingTile);
		Assert.Same(Tile.NONE, worker.tileWorked);
		Assert.False(worker.IsLaborer);

		Assert.True(city.TryAssignCitizen(game, player, target));
		Assert.Same(worker, target.personWorkingTile);
		Assert.Same(target, worker.tileWorked);
		Assert.True(worker.IsLaborer);
		Assert.True(city.TryAssignCitizen(game, player, target));
		Assert.True(city.TryAssignCitizen(game, player, city.location));
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
	}

	[Fact]
	public void InvalidAssignmentsPreserveTheGovernorAndExistingWorker() {
		city.SetGovernor(game, GovernorFocus.Growth);
		var worker = Assert.Single(city.residents);
		Tile tile = worker.tileWorked;
		var foreign = game.players.First(p => !p.isHuman && !p.isBarbarians);
		Assert.False(city.TryAssignCitizen(game, foreign, tile));
		Assert.False(city.TryAssignCitizen(game, foreign, city.location));
		Assert.False(city.TryAssignCitizen(game, player, Tile.NONE));
		worker.isResisting = true;
		Assert.False(city.TryAssignCitizen(game, player, tile));
		Assert.False(city.TryAssignCitizen(game, player, target));
		worker.isResisting = false;
		game.citizenTypes.RemoveAll(t => !t.IsDefaultCitizen);
		Assert.False(city.TryAssignCitizen(game, player, tile));
		Assert.Same(worker, tile.personWorkingTile);
		Assert.Equal(GovernorFocus.Growth, city.Governor);
	}

	[Fact]
	public void OrdersTakePriorityAndRepeatedUnitsKeepTheirPosition() {
		city.SetGovernor(game, GovernorFocus.Growth);
		Assert.True(city.QueueProduction(game, improvement));
		Assert.False(city.QueueProduction(game, improvement));
		Assert.True(city.QueueProduction(game, warrior));
		Assert.True(city.QueueProduction(game, warrior));
		Finish();
		Assert.Same(improvement, city.itemBeingProduced);
		Assert.False(city.QueueProduction(game, improvement));
		Finish();
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Same(warrior, Assert.Single(city.ProductionQueue));
		Finish();
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Empty(city.ProductionQueue);
	}

	[Fact]
	public void MovingAcrossMultipleSlotsPreservesOtherOrdersAndActiveProject() {
		city.SetStoredShields(4);
		var wealth = game.Inflows.First();
		var worker = city.ListProductionOptions(game).OfType<UnitPrototype>().First(u => u != warrior);
		IProducible[] initial = [warrior, worker, improvement, warrior, wealth];
		foreach (var item in initial) Assert.True(city.QueueProduction(game, item));

		Assert.True(city.MoveOrderTo(0, 2));
		Assert.Equal(new IProducible[] { worker, improvement, warrior, warrior, wealth }, city.ProductionQueue);
		Assert.True(city.MoveOrderTo(2, 0));
		Assert.False(city.MoveOrderTo(4, 0));
		Assert.False(city.MoveOrderTo(0, 4));
		Assert.False(city.MoveOrderTo(-1, 0));
		Assert.False(city.MoveOrderTo(0, 5));
		Assert.False(city.MoveOrderTo(1, 1));
		Assert.Equal(initial, city.ProductionQueue);
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Equal(4, city.shieldsStored);
	}

	[Fact]
	public void ImportedPlanPreservesRepeatUnitsButEndsAtWealth() {
		var wealth = game.Inflows.First();
		player.productionPlan = new IProducible[] { improvement, warrior, improvement, warrior, wealth, warrior }
			.Select(ProductionOrder.From).ToList();
		Assert.True(city.ApplyProductionPlan(game));
		Assert.Same(improvement, city.itemBeingProduced);
		Assert.Equal(new IProducible[] { warrior, warrior, wealth }, city.ProductionQueue);
	}

	[Fact]
	public void EditingTheQueuePreservesShieldsAndContinuousProductionStaysLast() {
		city.SetStoredShields(4);
		var wealth = game.Inflows.First();
		city.QueueProduction(game, warrior);
		city.QueueProduction(game, improvement);
		city.MoveOrder(1, -1);
		city.RemoveOrder(1);
		Assert.True(city.QueueProduction(game, wealth));
		Assert.False(city.QueueProduction(game, warrior));
		city.MoveOrder(1, -1);
		Assert.Same(improvement, city.ProductionQueue.First());
		Assert.Same(wealth, city.ProductionQueue.Last());
		Assert.Equal(4, city.shieldsStored);
		city.SetItemBeingProduced(improvement);
		Assert.Same(wealth, Assert.Single(city.ProductionQueue));
		Finish();
		Assert.Same(wealth, city.itemBeingProduced);
		Assert.True(city.QueueProduction(game, warrior));
		Assert.Same(warrior, city.itemBeingProduced);
	}

	[Fact]
	public void ReplacingASlotValidatesTheResultBeforeChangingTheQueue() {
		var wealth = game.Inflows.First();
		city.SetStoredShields(4);
		Assert.True(city.SetProductionOrder(game, 0, warrior));
		Assert.True(city.SetProductionOrder(game, 1, warrior));
		Assert.True(city.SetProductionOrder(game, 2, wealth));
		Assert.True(city.SetProductionOrder(game, 0, improvement));
		Assert.True(city.SetProductionOrder(game, 0, improvement));
		Assert.False(city.SetProductionOrder(game, 1, improvement));
		Assert.False(city.SetProductionOrder(game, 0, wealth));
		Assert.False(city.SetProductionOrder(game, 3, warrior));
		Assert.False(city.SetProductionOrder(game, 4, warrior));
		Assert.False(city.SetProductionOrder(game, -1, warrior));
		Assert.Equal(new IProducible[] { improvement, warrior, wealth }, city.ProductionQueue);
		Assert.True(city.SetProductionOrder(game, 2, warrior));
		Assert.True(city.QueueProduction(game, warrior));
		Assert.Equal(4, city.shieldsStored);
		Finish();
		Assert.Same(improvement, city.itemBeingProduced);
	}

	[Fact]
	public void ClearingFutureOrdersPreservesTheCurrentProjectAndCitySettings() {
		city.SetGovernor(game, GovernorFocus.Growth);
		Assert.True(city.SetRallyPoint(target));
		city.SetStoredShields(4);
		city.QueueProduction(game, improvement);
		city.SaveProductionPlan();
		city.ClearProductionQueue();
		Assert.Empty(city.ProductionQueue);
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Equal(4, city.shieldsStored);
		Assert.Equal(GovernorFocus.Growth, city.Governor);
		Assert.Same(target, city.RallyPoint);
		Assert.True(city.ApplyProductionPlan(game));
		Assert.Same(improvement, Assert.Single(city.ProductionQueue));
	}

	[Fact]
	public void OnlyTheCurrentProjectCanUseShieldsAlreadyInTheBox() {
		int fromScratch = city.TurnsToProduce(warrior);
		Assert.InRange(fromScratch, 2, int.MaxValue - 1);
		city.SetStoredShields(player.ShieldCost(warrior) - 1);
		Assert.Equal(1, city.TurnsToProduce(warrior));
		Assert.Equal(fromScratch, city.TurnsToProduce(warrior, useStoredShields: false));
	}

	[Fact]
	public void SkipsAnOrderThatBecameUnavailable() {
		city.QueueProduction(game, improvement);
		city.QueueProduction(game, warrior);
		city.AddBuilding(improvement);
		Finish();
		Assert.Same(warrior, city.itemBeingProduced);
		Assert.Empty(city.ProductionQueue);
	}

	[Fact]
	public void OrdersAndTemplateRoundTripAndResolveAgainstLoadedRules() {
		Assert.Equal(game.turn, city.foundedTurn);
		city.QueueProduction(game, improvement);
		city.QueueProduction(game, warrior);
		city.SaveProductionPlan();
		city.SetGovernor(game, GovernorFocus.Commerce);
		Assert.True(city.SetRallyPoint(target));
		var loaded = SaveGame.FromGameData(game).Clone().ToGameData(fixture.behaviors);
		EngineStorage.InitializeGameDataForTests(loaded);
		var restored = loaded.cities.Single(c => c.id == city.id);
		Assert.Equal(city.foundedTurn, restored.foundedTurn);
		Assert.Same(loaded.Buildings.Single(b => b.name == improvement.name), restored.ProductionQueue[0]);
		Assert.Same(restored.itemBeingProduced, restored.ProductionQueue[1]);
		Assert.Equal(GovernorFocus.Commerce, restored.Governor);
		Assert.Same(loaded.map.tileAt(target.XCoordinate, target.YCoordinate), restored.RallyPoint);
		restored.RemoveOrder(0);
		Assert.True(restored.ApplyProductionPlan(loaded));
		Assert.Equal(2, restored.ProductionQueue.Count);
	}

	[Fact]
	public void OtherCitiesCanReuseAPlanAndSkipBuildingsTheyOwn() {
		city.QueueProduction(game, improvement);
		city.QueueProduction(game, warrior);
		city.SaveProductionPlan();
		City other = OtherCity();
		other.AddBuilding(improvement);
		Assert.True(other.ApplyProductionPlan(game));
		Assert.Same(warrior, other.itemBeingProduced);
		Assert.Same(warrior, Assert.Single(other.ProductionQueue));
		Assert.Equal(2, city.ProductionQueue.Count);
	}

	[Fact]
	public void CityTransferCancelsOrdersAndGovernorButKeepsTheOldOwnersTemplate() {
		var other = OtherCity();
		other.SetItemBeingProduced(warrior);
		other.QueueProduction(game, warrior);
		other.SaveProductionPlan();
		other.SetGovernor(game, GovernorFocus.Balanced);
		Assert.True(city.SetRallyPoint(target, wholeContinent: true));
		Assert.Same(target, other.RallyPoint);
		var buyer = game.players.First(p => !p.isHuman && !p.isBarbarians);
		CityInteractions.TradeCity(other, buyer);
		Assert.Empty(other.ProductionQueue);
		Assert.Null(other.RallyPoint);
		Assert.Equal(GovernorFocus.Manual, other.Governor);
		Assert.Same(target, city.RallyPoint);
		Assert.Empty(buyer.productionPlan);
		Assert.Equal(2, player.productionPlan.Count);
		city.SetRallyPoint(null, wholeContinent: true);
		Assert.Null(city.RallyPoint);
	}

	[Fact]
	public async Task NewlyProducedTroopsWalkToTheRallyPointOnTheirTurn() {
		Assert.True(city.SetRallyPoint(target));
		Finish();
		var troop = player.units.Last();
		Assert.Same(city.location, troop.location);
		Assert.True(troop.IsBusy());
		Assert.Same(target, troop.path.destination);
		bool previous = EngineStorage.animationsEnabled;
		try {
			EngineStorage.animationsEnabled = false;
			troop.OnBeginTurn();
			await troop.PerformBusyAction();
			Assert.Same(target, troop.location);
		} finally {
			EngineStorage.animationsEnabled = previous;
		}
	}

	[Fact]
	public void RallyOrdersAvoidUnknownAndHostileTiles() {
		var unknown = game.map.tiles.First(t => !player.tileKnowledge.isTileKnown(t));
		Assert.False(city.SetRallyPoint(unknown));
		Assert.True(city.SetRallyPoint(target));
		var foreign = game.players.First(p => !p.isHuman && !p.isBarbarians);
		game.SpawnUnit(foreign, warrior, target);
		Finish();
		Assert.False(player.units.Last().IsBusy());
	}

	[Fact]
	public void GovernorReassignsWorkersAndManualControlKeepsAssignments() {
		city.SetGovernor(game, GovernorFocus.Production);
		var worker = city.residents.First();
		Assert.NotSame(Tile.NONE, worker.tileWorked);
		Assert.Same(worker, worker.tileWorked.personWorkingTile);
		var worked = worker.tileWorked;
		Assert.True(CityTileAssignmentAI.CalculateTileYieldScore(worked, 0, player, GovernorFocus.Growth)
			> CityTileAssignmentAI.CalculateTileYieldScore(worked, 0, player));
		city.SetGovernor(game, GovernorFocus.Manual);
		Assert.Same(worked, worker.tileWorked);
	}
}
