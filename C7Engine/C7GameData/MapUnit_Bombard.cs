using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using C7Engine;

namespace C7GameData {
	public partial class MapUnit {
		private List<AnimatedEffect> hitList = [AnimatedEffect.Hit, AnimatedEffect.Hit2, AnimatedEffect.Hit3, AnimatedEffect.Hit5];

		public enum BombardTarget {
			None,
			City,
			Unit,
			Improvement,
			Nuclear, // any square in a nuclear weapon's reach
		}

		public bool HasBombardAbility() {
			return this.unitType.actions.Contains(UnitAction.Bombard) || HasAirMission(UnitAction.Bombing);
		}

		public bool CanBombardTile(Tile tile) {
			return CanBombardTile(tile, out _);
		}

		/// <summary>
		/// Whether this unit can bombard a tile, regardless of status (other than having already attacked this turn), except locked alliance, because nothing can break it.<br/>
		/// Locked alliances are more protective of tiles/units etc, than even our own;<br/>
		/// While we can pillage our own tiles, we can't pillage a tile belonging to a locked ally.
		/// </summary>
		/// <param name="tile"></param>
		/// <param name="bombardTarget"></param>
		/// <returns></returns>
		public bool CanBombardTile(Tile tile, out BombardTarget bombardTarget) {
			bombardTarget = BombardTarget.None;

			if (unitType.nuclearWeapon) {
				if (!CanNukeTile(tile))
					return false;
				bombardTarget = BombardTarget.Nuclear;
				return true;
			}

			// Bombardment counts as the unit's attack for the turn.
			if (!CanAttackThisTurn())
				return false;

			// Planes bomb anything within their operational range, but only
			// with their whole turn.
			if (IsAirUnit() && !CanFlyMission())
				return false;
			int range = IsAirUnit() ? this.unitType.operationalRange : this.unitType.bombardRange;
			if (this.location.DistanceTo(tile) > range)
				return false;

			if (this.unitType.bombard == 0)
				return false;

			if (tile.HasCity() && tile.cityAtTile.owner == this.owner)
				return false;

			if (tile.HasCity() && EngineStorage.gameData.AreInLockedPeace(this.owner, tile.cityAtTile.owner))
				return false;

			if (tile.HasCity())
				bombardTarget = BombardTarget.City;

			MapUnit target = tile.FindTopDefenderForBombard(this);

			// TODO: Consider colony on neutral tile (allies && potential enemies)

			if (tile.overlays.GetManMadeImprovements().Any()) {
				if (target == NONE) {
					if (tile.OwningPlayer() != null && EngineStorage.gameData.AreInLockedPeace(this.owner, tile.OwningPlayer()))
						return false;
				}

				if (target != NONE) {
					bombardTarget = BombardTarget.Unit;
					if (EngineStorage.gameData.AreInLockedPeace(this.owner, target.owner))
						return false;

					if (target.IsCombatUnit() && target.owner != this.owner) {
						return true;
					}
				}

				if (tile.OwningPlayer() != null && EngineStorage.gameData.AreInLockedPeace(this.owner, tile.OwningPlayer()))
					return false;

				bombardTarget = BombardTarget.Improvement;
			} else {
				if (target != NONE) {
					if (!target.IsCombatUnit())
						return false;
					if (target.IsCombatUnit() && target.owner == this.owner)
						return false;
					if (EngineStorage.gameData.AreInLockedPeace(this.owner, target.owner))
						return false;

					bombardTarget = BombardTarget.Unit;
				}
			}

			if (bombardTarget == BombardTarget.None)
				return false;

			return true;
		}

		public async Task Bombard(Tile tile, bool precision = false) {
			// Could check canBombardTile(..) again, but no need really

			if (unitType.nuclearWeapon) {
				if (!CanNukeTile(tile))
					return;
				await NuclearStrike.Launch(EngineStorage.gameData, this, tile, GameData.rng);
				return;
			}

			MapUnit target = tile.FindTopDefenderForBombard(this);

			var hasTargetUnit = target != NONE && target.owner != owner;
			var hasForeignCity = tile.HasCity() && tile.cityAtTile.owner != owner;
			// TODO: Skip obsolete buildings (see Building.IsObsolete).
			var hasCityWalls = hasForeignCity && tile.cityAtTile.GetBuildings().Any(b => b.building.providesWalls);
			var hasTileImprovements = tile.HasImprovements;

			if (!(hasTargetUnit || hasTileImprovements || hasForeignCity))
				return; // Nothing to bombard

			if (!CanAttackThisTurn())
				return;
			hasAttackedThisTurn = true;

			// A plane flies to the target and may be met on the way (see
			// AirDefense); either way the mission takes its turn.
			if (IsAirUnit()) {
				Wake();
				AirDefense.Outcome outcome = AirDefense.Defend(EngineStorage.gameData, this, tile, GameData.rng);
				if (outcome != AirDefense.Outcome.Through) {
					movementPoints.onConsumeAll();
					return;
				}
			}

			facingDirection = location.DirectionTo(tile);

			if (precision && hasForeignCity)
				await BombardCity(tile, precision: true);
			else if (hasCityWalls)
				await BombardCityWalls(tile);
			else if (hasTargetUnit)
				await BombardUnits(tile, target);
			else if (hasForeignCity)
				await BombardCity(tile);
			else
				await BombardTileImprovements(tile);

			if (IsAirUnit())
				movementPoints.onConsumeAll();

			// A missile is spent in its strike (manual p.104).
			if (unitType.cruiseMissile)
				EngineStorage.gameData.RemoveUnit(this);
		}

		private async Task BombardCityWalls(Tile tile) {
			// CF Civilopedia: City walls have a land bombardment defense of 8
			// CF Civilopedia: Coastal defences have a land bombardment defense of 8
			// Anecdotal: "City walls are hit first."
			// TODO: Make configurable

			const int wallDefence = 8;

			var hitCount = 0;

			var walls = tile.cityAtTile.GetBuildings().First(b => b.building.providesWalls);

			double bombardStrength  = StrengthVersus(null, CombatRole.Bombard, facingDirection);
			double defenderStrength = wallDefence;
			double attackerOdds = bombardStrength / (bombardStrength + defenderStrength);
			if (Double.IsNaN(attackerOdds))
				return;

			if (tile.cityAtTile.GetBuildings().Contains(walls)) {
				await RunAnimatedBombard(tile, attackerOdds, () => {
					hitCount += 1;
					tile.cityAtTile.RemoveBuilding(walls);
				});
			}

			TriggerPopUp(hitCount, tile, Translation.TrFormat("The Walls of {0} have been destroyed.", tile.cityAtTile.name));
		}

		private async Task BombardUnits(Tile tile, MapUnit target) {
			// TODO: Make configurable

			movementPoints.onUnitMove(1);
			await animateAsync(AnimatedAction.ATTACK1);

			// TODO: Figure out the bombard defense that walls grant.
			double bombardStrength  = StrengthVersus(target, CombatRole.Bombard, facingDirection);
			// An army is hit through the member that would fight for it.
			double defenderStrength = target.Combatant(this, CombatRole.BombardDefense).StrengthVersus(this, CombatRole.BombardDefense, facingDirection);
			double attackerOdds = bombardStrength / (bombardStrength + defenderStrength);
			if (Double.IsNaN(attackerOdds))
				return;

			var tries = 0;
			var hitCount = 0;

			while (tries < unitType.rateOfFire) {
				tries++;
				if (target.CombatHitPoints() - hitCount <= 1 && tile.IsLand() && !this.unitType.isLandBombardmentLethal)
					break;
				if (target.CombatHitPoints() - hitCount <= 1 && tile.IsWater() && !this.unitType.isSeaBombardmentLethal)
					break;

				var r = GameData.rng.NextDouble();
				if (r < attackerOdds) {
					hitCount++;
				}
			}

			if (hitCount > 0) {
				for (int i = 0; i < hitCount; ++i) {
					target.TakeHit(this, CombatRole.BombardDefense);
					await tile.AnimateAsync(this.hitList[GameData.rng.Next(0, hitList.Count)]);
				}

			} else
				await tile.AnimateAsync(tile.IsWater() ? AnimatedEffect.WaterMiss : AnimatedEffect.Miss);

			if (target.CombatHitPoints() <= 0) {
				RollToPromote(target);
				await target.animateAsync(AnimatedAction.DEATH, AnimationEnding.Pause);
				target.RemoveFromPlay();
				// Target destroyed, skip remaining fire -- TODO: Re-target?
			}

			TriggerPopUp(hitCount, tile, Translation.Tr(IsAirUnit() ? "Bombing run successful! Enemy units injured." : "Artillery bombardment successful! Enemy units injured."));
		}

		private async Task BombardCity(Tile tile, bool precision = false) {
			// Anecdotal: If there are no units left to hit, then citizens or buildings are hit, apparently with same probability.
			// Anecdotal: "buildings (if I remember correctly) have a defense value of 16"
			// Anecdotal: It seems population is killed off more quickly than buildings.
			// TODO: Make configurable

			const int buildingDefence = 16;
			const int populationDefence = 12;
			const float buildingOrPopulationOdds = 0.5f;

			// TODO: probably not canon to exclude palace
			List<CityBuilding> eligibleBuildingsForBombardment = tile.cityAtTile.GetBuildings().Where(b => !b.building.isCenterOfEmpire).ToList();

			// Precision bombing goes for the buildings while there are any.
			var targetBuildings = (precision || GameData.rng.NextDouble() <= buildingOrPopulationOdds) && eligibleBuildingsForBombardment.Count > 0;
			var defence = targetBuildings ? buildingDefence : populationDefence;
			var destroyMsg = string.Empty;
			Action remover = targetBuildings
				? () =>
				{
					var building = eligibleBuildingsForBombardment
						.OrderBy(x => GameData.rng.Next()).First();
					tile.cityAtTile.RemoveBuilding(building);
					destroyMsg = Translation.TrFormat("The {0} of {1} has been destroyed!", Translation.Tr(building.building.name), tile.cityAtTile.name);
				}
			: () =>
				{
					tile.cityAtTile.RemoveRandomCitizen();
					destroyMsg = Translation.TrFormat("Some of {0}'s citizens have been killed!", tile.cityAtTile.name);
				};

			var hitCount = 0;

			double bombardStrength  = StrengthVersus(null, CombatRole.Bombard, facingDirection);
			double defenderStrength = defence;
			double attackerOdds = bombardStrength / (bombardStrength + defenderStrength);
			if (Double.IsNaN(attackerOdds))
				return;

			await RunAnimatedBombard(tile, attackerOdds, () => {
				hitCount += 1;
				remover();
			});

			TriggerPopUp(hitCount, tile, destroyMsg);
		}

		private async Task BombardTileImprovements(Tile tile) {
			// Anecdotal: "arty seems to wipe out improvement on 75% or more of the shots"
			// ==> Artillery.bombard : 12 --> TileImprovement.Defense : 3
			// TODO: Make configurable

			const int tileImprovementDefence = 3;

			var hitCount = 0;

			var improvement = tile.overlays.GetManMadeImprovements()
				.OrderBy(x => GameData.rng.Next()).FirstOrDefault();

			// Anecdotal, just by observing the game; I think rate of fire doesn't apply to improvements
			double bombardStrength  = StrengthVersus(null, CombatRole.Bombard, facingDirection);
			double defenderStrength = tileImprovementDefence;
			double attackerOdds = bombardStrength / (bombardStrength + defenderStrength);
			if (Double.IsNaN(attackerOdds))
				return;

			await RunAnimatedBombard(tile, attackerOdds, () => {
				hitCount += 1;
				// Remove top improvement
				tile.overlays.Remove(improvement);
				// "Replace" with downgraded improvement if it exists
				tile.overlays.Add(improvement?.upgradesFrom);
				// TODO: Re-target?
			});

			TriggerPopUp(hitCount, tile, Translation.TrFormat(IsAirUnit() ? "Bombing run successful! Destroyed {0}." : "Artillery bombardment successful! Destroyed {0}.", Translation.Tr(improvement?.key)));
		}

		private async Task RunAnimatedBombard(Tile tile, double attackerOdds, Action callback) {
			await animateAsync(AnimatedAction.ATTACK1);
			movementPoints.onUnitMove(1);
			if (GameData.rng.NextDouble() < attackerOdds) {
				await tile.AnimateAsync(this.hitList[GameData.rng.Next(0, hitList.Count)]);
				callback();
			} else
				await tile.AnimateAsync(tile.IsWater() ? AnimatedEffect.WaterMiss : AnimatedEffect.Miss);
		}

		private void TriggerPopUp(int hitCount, Tile tile, string successMessage) {
			if (hitCount > 0)
				new MsgShowTemporaryPopup(owner.id, successMessage, tile).send();
			else
				new MsgShowTemporaryPopup(owner.id, Translation.Tr(IsAirUnit() ? "Bombing run failed." : "Artillery bombardment failed."), tile).send();
		}

	}
}
