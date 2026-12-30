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
			if (!Tile.IsTileValid(tile)) return false;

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

			MapUnit target = tile.FindTopDefenderForBombard(this);
			if (target != NONE && target.owner != owner) {
				// One confirmation cannot authorize hitting a different nation's
				// fortifications or garrison on a mixed scenario square.
				if (tile.HasCity() && tile.cityAtTile.owner != target.owner) return false;
				if (EngineStorage.gameData.AreInLockedPeace(owner, target.owner)) return false;
				bombardTarget = BombardTarget.Unit;
			} else if (tile.HasCity()) {
				// City roads are never the target of an attack on a town.
				bombardTarget = BombardTarget.City;
			} else if (PillageTarget(tile) != null) {
				if (BombardVictim(tile, BombardTarget.Improvement) is Player holder
						&& EngineStorage.gameData.AreInLockedPeace(owner, holder)) return false;
				bombardTarget = BombardTarget.Improvement;
			}
			return bombardTarget != BombardTarget.None;
		}

		// Targeting and execution must agree about whom the strike affects.
		// Installations outside cultural borders have an independent owner.
		public Player BombardVictim(Tile tile, BombardTarget kind) => kind switch {
			BombardTarget.City => tile.cityAtTile?.owner,
			BombardTarget.Unit => tile.FindTopDefenderForBombard(this) is MapUnit unit && unit != NONE ? unit.owner : null,
			BombardTarget.Improvement => tile.OwningPlayer()
				?? (tile.HoldingsOwner() is ID id ? EngineStorage.gameData.GetPlayer(id) : null),
			_ => null,
		};

		public async Task Bombard(Tile tile, bool precision = false) {
			if (unitType.nuclearWeapon) {
				await NuclearStrike.Launch(EngineStorage.gameData, this, tile, GameData.rng);
				return;
			}

			// The UI can preview a future declaration of war. Execution, including
			// AI missions, requires a legal target and an actual state of war.
			if (!movementPoints.canMove || !CanBombardTile(tile, out var kind)) return;
			if (precision ? !CanPrecisionBombTile(tile) : !HasBombardAbility()) return;
			bool hasForeignCity = tile.HasCity();
			bool hasTargetUnit = kind == BombardTarget.Unit;
			MapUnit target = hasTargetUnit ? tile.FindTopDefenderForBombard(this) : NONE;
			Player victim = hasTargetUnit ? target.owner : BombardVictim(tile, kind);
			if (victim != null && victim != owner && owner.IsAtPeaceWith(victim)) return;

			hasAttackedThisTurn = true;
			Treaties.OnAttack(owner, victim, tile, EngineStorage.gameData);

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

			if (precision && hasForeignCity) {
				await BombardCity(tile, targetBuilding: tile.cityAtTile.BombardableBuildings().Any());
				// Precision bombing can make a second pass, without another
				// interception, and re-evaluates the remaining targets.
				if (GameData.rng.Next(32) == 0 && tile.HasCity())
					await BombardCity(tile, targetBuilding: tile.cityAtTile.BombardableBuildings().Any(), secondPass: true);
			}
			else if (hasForeignCity && BombardFortification(tile.cityAtTile) is CityBuilding fort)
				await BombardCity(tile, fortification: fort);
			else if (hasForeignCity) {
				// An ordinary air raid may hit residents (0) or buildings
				// (1) before considering the garrison. Larger stacks add
				// more unit outcomes. Without a defender, reroll between 0/1.
				int choice = 2;
				if (IsAirUnit()) {
					int count = tile.BombardTargets(this).Count(u => u.IsAirUnit() || u.CombatHitPoints() > 1);
					choice = GameData.rng.Next(count > 8 ? 6 : count > 4 ? 5 : 4);
				}
				if (choice >= 2 && hasTargetUnit)
					await BombardUnits(tile, target);
				else
					await BombardCity(tile, targetBuilding: (choice >= 2 ? GameData.rng.Next(2) : choice) == 1);
			}
			else if (hasTargetUnit)
				await BombardUnits(tile, target);
			else
				await BombardTileImprovements(tile);

			if (IsAirUnit())
				movementPoints.onConsumeAll();

			// A missile is spent in its strike (manual p.104).
			if (unitType.cruiseMissile)
				EngineStorage.gameData.RemoveUnit(this);
		}

		private int FortificationDefense(Building b) => IsWaterUnit() ? b.navalBombardDefense : b.bombardDefense;

		// Keep the fortifications-first targeting rule, using the defense for
		// this attacker's domain. Neither kind intercepts air missions.
		internal CityBuilding BombardFortification(City city) {
			if (IsAirUnit())
				return null;
			return city.BombardableBuildings()
				.Where(cb => FortificationDefense(cb.building) > 0 && city.IsBuildingActive(cb.building))
				.MaxBy(cb => FortificationDefense(cb.building));
		}

		internal bool CanKillByBombardment(MapUnit target) => target.IsAirUnit()
			|| (target.IsWaterUnit() ? unitType.isSeaBombardmentLethal : unitType.isLandBombardmentLethal);

		private async Task BombardUnits(Tile tile, MapUnit target) {
			movementPoints.onUnitMove(1);
			await animateAsync(AnimatedAction.ATTACK1);

			double bombardStrength  = StrengthVersus(target, CombatRole.Bombard, facingDirection);
			// An army is hit through the member that would fight for it.
			double defenderStrength = target.Combatant(this, CombatRole.BombardDefense).StrengthVersus(this, CombatRole.BombardDefense, facingDirection);
			double attackerOdds = RoundWinChance(bombardStrength, defenderStrength, tile.HasCity() && target.IsWaterUnit());
			if (Double.IsNaN(attackerOdds))
				return;

			bool lethal = CanKillByBombardment(target);
			int damageLimit = target.CombatHitPoints() - (lethal ? 0 : 1);
			int hitCount = 0;
			for (int shot = 0; shot < unitType.rateOfFire && hitCount < damageLimit; ++shot) {
				if (RollHit(attackerOdds))
					hitCount++;
			}

			if (hitCount > 0) {
				for (int i = 0; i < hitCount; ++i) {
					target.TakeHit(this, CombatRole.BombardDefense);
					await tile.AnimateAsync(hitList[Random.Shared.Next(hitList.Count)]);
				}

			} else
				await tile.AnimateAsync(tile.IsWater() ? AnimatedEffect.WaterMiss : AnimatedEffect.Miss);

			if (hitCount > 0 && target.CombatHitPoints() == 1) {
				WarWeariness.OnLoss(target.owner, owner);
				Attitude.RecordWarDamage(target.owner, owner, 1);
			}

			if (target.CombatHitPoints() <= 0) {
				RollToPromote(target);
				await target.animateAsync(AnimatedAction.DEATH, AnimationEnding.Pause);
				target.RemoveFromPlay();
				// Target destroyed, skip remaining fire -- TODO: Re-target?
			}

			TriggerPopUp(hitCount, tile, Translation.Tr(IsAirUnit() ? "Bombing run successful! Enemy units injured." : "Artillery bombardment successful! Enemy units injured."));
		}

		// Static targets use raw bombard strength and integer defense
		// after terrain and city modifiers, without river or radar.
		internal double StaticBombardChance(Tile tile, int baseDefense) {
			double modifier = tile.overlayTerrainType.defenseBonus.amount;
			if (tile.HasCity())
				modifier += tile.cityAtTile.GetDefenseBonuses().Sum(b => b.amount);
			else
				modifier += tile.overlays.GetDefenseBonuses().Sum(b => b.amount);
			long percent = Math.Max(0, 100 + (long)Math.Round(modifier * 100));
			return RoundWinChance(unitType.bombard, baseDefense * percent / 100);
		}

		private async Task BombardCity(Tile tile, bool targetBuilding = false, CityBuilding fortification = null,
				bool secondPass = false) {
			City city = tile.cityAtTile;
			GameData game = EngineStorage.gameData;
			int defense = fortification != null ? FortificationDefense(fortification.building)
				: targetBuilding ? game.rules.BuildingDefensiveBonus : game.rules.CitizenDefensiveBonus;
			bool canHit = fortification != null || targetBuilding || city.residents.Count > 1;
			double odds = canHit ? StaticBombardChance(tile, defense) : 0;
			string message = null;
			await RunAnimatedBombard(tile, odds, () => {
				CityBuilding building = fortification;
				if (targetBuilding) {
					// Start at a random ruleset index and wrap to the first
					// destructible building actually present in the city.
					int start = GameData.rng.Next(game.Buildings.Count);
					building = city.BombardableBuildings().MinBy(cb =>
						(game.Buildings.IndexOf(cb.building) - start + game.Buildings.Count) % game.Buildings.Count);
					if (building == null) return;
				}
				if (building != null) {
					city.RemoveBuilding(building);
					message = Translation.TrFormat("The {0} of {1} has been destroyed!", Translation.Tr(building.building.name), city.name);
				} else {
					city.RemoveRandomCitizen();
					message = Translation.TrFormat("Some of {0}'s citizens have been killed!", city.name);
				}
				Attitude.RecordWarDamage(city.owner, owner, 1);
			}, secondPass);
			TriggerPopUp(message == null ? 0 : 1, tile, message);
		}

		private async Task BombardTileImprovements(Tile tile) {
			var hitCount = 0;
			var improvement = PillageTarget(tile);
			if (improvement == null) return;

			// Conquests 0x4a24f0 uses a fixed base defense for improvements.
			double attackerOdds = StaticBombardChance(tile, 16);
			await RunAnimatedBombard(tile, attackerOdds, () => {
				hitCount += 1;
				// Conquests strips rail first. The next hit takes out road
				// and mine/irrigation together, leaving fortifications for later.
				// https://forums.civfanatics.com/threads/modding-q-a.609965/page-5
				tile.DestroyImprovement(improvement, downgrade: true);
				if (improvement.key == Tile.TileOverlays.ROAD &&
					tile.overlays.ImprovementAtLayer(TerrainImprovement.Layer.ResourceDevelopment) is TerrainImprovement field)
					tile.DestroyImprovement(field, downgrade: true);
				if (tile.IsLand() && !tile.IsRoaded() && unitType.flags.Contains(Save.SaveUnitPrototype.Flag.CreateCraters))
					Tile.TryAddCraters(tile);
				NotifyImprovementLoss(tile);
			});

			TriggerPopUp(hitCount, tile, Translation.TrFormat(IsAirUnit() ? "Bombing run successful! Destroyed {0}." : "Artillery bombardment successful! Destroyed {0}.", Translation.Tr(improvement?.key)));
		}

		private async Task RunAnimatedBombard(Tile tile, double attackerOdds, Action callback, bool secondPass = false) {
			await animateAsync(AnimatedAction.ATTACK1);
			if (!secondPass) movementPoints.onUnitMove(1);
			for (int shot = 0; shot < unitType.rateOfFire && attackerOdds > 0; shot++) {
				if (!RollHit(attackerOdds)) continue;
				await tile.AnimateAsync(hitList[Random.Shared.Next(hitList.Count)]);
				callback();
				return;
			}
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
