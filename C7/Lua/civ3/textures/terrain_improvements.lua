local terrain_improvements = {}

local TERRAIN = "Art/Terrain/"
local CITIES = "Art/Cities/"

--[[
TerrainBuildings.pcx contains multiple pieces of art in a grid, with each
item being 128x64 pixesl.

The basic version is:
  Fortress (ancient)     | Colony (an)   | Barb camp
  Fortress (medieval)    | Colony (me)   | Mine
  Fortress (industrial)  | Colony (in)   | Empty
  Fortress (modern)      | Colony (mo)   | Empty
--]]
local function make_entry(x, y)
  return {
    path = TERRAIN .. "TerrainBuildings.pcx",
    crop_region = { 128 * x, 64 * y, 128, 64 },
    shadows = false,
  }
end

terrain_improvements = {
  mine = make_entry(2, 1),
  fortress = make_entry(0, 0),
  barricade = make_entry(3, 0),
  -- A colony looks like its owner's era: ancient, medieval, industrial,
  -- modern.
  colony_0 = make_entry(1, 0),
  colony_1 = make_entry(1, 1),
  colony_2 = make_entry(1, 2),
  colony_3 = make_entry(1, 3),
}

-- Conquests' airfields, radar towers and outposts, 128x64 cells; the
-- airfield is the first one.
terrain_improvements.airfield = {
  path = TERRAIN .. "x_airfields and detect.PCX",
  crop_region = { 0, 0, 128, 64 },
  shadows = false,
}

-- Below the airfields the file has tall 128x128 cells standing on the
-- lower half: the outposts of the ancient, medieval and industrial eras,
-- then the radar tower.
local function detect_entry(x, y)
  return {
    path = TERRAIN .. "x_airfields and detect.PCX",
    crop_region = { 128 * x, 64 + 128 * y, 128, 128 },
    shadows = false,
  }
end

terrain_improvements.outpost_0 = detect_entry(0, 0)
terrain_improvements.outpost_1 = detect_entry(1, 0)
terrain_improvements.outpost_2 = detect_entry(2, 0)
terrain_improvements.radarTower = detect_entry(0, 1)

terrain_improvements.irrigation = {
  grass = TERRAIN .. "irrigation.pcx",
  desert = TERRAIN .. "irrigation DESETT.pcx",
  plains = TERRAIN .. "irrigation PLAINS.pcx",
  tundra = TERRAIN .. "irrigation TUNDRA.pcx",
}

terrain_improvements.railroad = TERRAIN .. "railroads.pcx"

terrain_improvements.road = TERRAIN .. "roads.pcx"

terrain_improvements.ruins = CITIES .. "DESTROY.PCX"
terrain_improvements.pollution = TERRAIN .. "pollution.pcx"
terrain_improvements.craters = TERRAIN .. "craters.pcx"
-- The obelisk of a victory location (Conquests).
terrain_improvements.victoryLocation = TERRAIN .. "x_victory.pcx"

return terrain_improvements
