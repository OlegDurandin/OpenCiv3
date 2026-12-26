local CITY_WIDTH = 166
local CITY_HEIGHT = 95

local cities = {
  extra_data = {
    -- The architecture of each culture group, by its number in the rules:
    -- American, European, Mediterranean, Mid East and Asian.
    paths = {
      "Art/Cities/rAMER.pcx",
      "Art/Cities/rEURO.pcx",
      "Art/Cities/rROMAN.pcx",
      "Art/Cities/rMIDEAST.pcx",
      "Art/Cities/rASIAN.pcx",
    },
    wallsPaths = {
      "Art/Cities/AMERWALL.pcx",
      "Art/Cities/EUROWALL.pcx",
      "Art/Cities/ROMANWALL.pcx",
      "Art/Cities/MIDEASTWALL.pcx",
      "Art/Cities/ASIANWALL.pcx",
    },
    default_style = 4,
  },
}

function cities:map_object_to_sprite(city_graphics_details)
  if (GAME_TYPE_NAME(city_graphics_details) ~= "CityGraphicsDetails") then
    error "Expected a CityGraphicsDetails object"
  end

  local style = city_graphics_details.cultureGroup + 1
  if self.extra_data.paths[style] == nil then
    style = self.extra_data.default_style
  end

  if city_graphics_details.hasWalls then
    return {
      path = self.extra_data.wallsPaths[style],
      crop_region = { 0, city_graphics_details.eraIndex * CITY_HEIGHT, CITY_WIDTH, CITY_HEIGHT },
      shadows = false,
    } 
  end 

  return {
    path = self.extra_data.paths[style],
    crop_region = { city_graphics_details.sizeRank * CITY_WIDTH, city_graphics_details.eraIndex * CITY_HEIGHT, CITY_WIDTH, CITY_HEIGHT },
    shadows = false,
  }
end
  
return cities