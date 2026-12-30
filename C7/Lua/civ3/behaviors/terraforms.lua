local YieldType = ENUMS.Tile_YieldType
local ResourceCategory = ENUMS.ResourceCategory
local GovernorFocus = ENUMS.GovernorFocus
local Civ3FoliageAction = ENUMS.TerrainType_Civ3FoliageAction

local terraforms = {}

terraforms.validators = {
  mine = function(context)
    local mine = context.terraform.Improvement
    return mine:GetYieldBonus(context.tile.overlayTerrainType, YieldType.Production) > 0
  end,
  irrigate = function(context)
    local irrigation = context.terraform.Improvement
    return context.tile:CanBeIrrigated(irrigation, context.player)
  end,
  clear_wetlands = function(context)
    return context.tile.overlayTerrainType.allowedFoliageAction == Civ3FoliageAction.ClearWetlands
  end,
  clear_forest = function(context)
    return context.tile.overlayTerrainType.allowedFoliageAction == Civ3FoliageAction.ClearForest
  end,
  plant_forest = function(context)
    return context.tile.overlayTerrainType.allowedFoliageAction == Civ3FoliageAction.PlantForest
  end,
  clear_damage = function(context)
    return context.tile:HasPollution()
  end,
}

terraforms.effects = {
  clear_wetlands = function(context)
    context.tile:ClearTerrainOverlay()
  end,
  clear_forest = function(context)
    context.tile:MaybeAwardForestClearingShields()
    context.tile:ClearTerrainOverlay()
  end,
  plant_forest = function(context)
    context.tile:PlantForest()
  end,
  clear_damage = function(context)
    context.tile:CleanPollution()
  end,
}

terraforms.ai_score = {}

local commerce_points = 1
local shield_points = 3
local food_points = 5

local resource_points = 20
local clear_forest_points = 2
local clear_wetlands_points = 3
-- Pollution takes all a square yields, so cleaning it comes first.
local clear_damage_points = 30
local railroad_transport_points = 10

-- placeholder
function terraforms.ai_score.default(_)
  return 0
end

function terraforms.ai_score.clear_wetlands(context)
  return clear_wetlands_points
end

function terraforms.ai_score.clear_damage(context)
  return clear_damage_points
end

function terraforms.ai_score.railroad(context)
  return railroad_transport_points
end

function terraforms.ai_score.clear_forest(context)
  if context.tile.hasHadForestCleared then
    return 0
  end

  -- TODO: Take the city's current production into account.
  -- There is no sense in chopping the forest, if the chopping bonus would be lost to overflow
  return clear_forest_points
end

function terraforms.ai_score.yield_improvement(context)
  local shortage = context.worked and context.foodSurplus < 0
  local food = food_points
  if shortage then
    food = 18
  elseif not context.canGrow or context.foodSurplus >= 2 then
    food = 1
  elseif context.focus == GovernorFocus.Growth then
    food = 8
  end
  local shields = context.focus == GovernorFocus.Production and 6 or shield_points
  return context.commerceChange * commerce_points + context.shieldChange * shields + context.foodChange * food
end

function terraforms.ai_score.road(context)
  local terrain = context.tile.overlayTerrainType
  local base_score = context.terraform.Improvement:GetYieldBonus(terrain, YieldType.Commerce) * commerce_points
  -- A road on a worked square starts paying for research immediately.
  -- Prefer it to a one-shield mine, but keep irrigation ahead when needed.
  if context.tile.personWorkingTile then
    base_score = base_score * 4
  end

  -- Provide an additional bonus for roading resources
  local resource = context.tile.Resource
  local category = resource.Category

  local important_resource = category == ResourceCategory.LUXURY or category == ResourceCategory.STRATEGIC
  local knows_about_resource = context.player.KnowsAboutResource(resource)

  if important_resource and knows_about_resource then
    return base_score + resource_points
  end

  return base_score
end

return terraforms
