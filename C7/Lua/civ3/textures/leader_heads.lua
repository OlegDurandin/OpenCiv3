local IMAGE_SIZE = 115

local leader_heads = {}

-- Rows of the sheet: 0 happy, 1 neutral, 2 angry; a column per era.
function leader_heads:map_object_to_sprite(player_or_civ)
  local era_index = 0
  local path = ""
  local mood = 1
  if (player_or_civ:GetType().Name == "MoodKey") then
    mood = player_or_civ.mood
    player_or_civ = player_or_civ.player
  end
  if (player_or_civ:GetType().Name == "Civilization") then
    era_index = 0
    path = player_or_civ.leaderArtFile
  elseif  (player_or_civ:GetType().Name == "Player") then
    era_index = player_or_civ.EraIndex()
    path = player_or_civ.civilization.leaderArtFile
  else
    error "Expected a Player or Civilization object"
  end

  local xOffset = era_index * IMAGE_SIZE
  local yOffset = mood * IMAGE_SIZE

  return {
    path = path,
    crop_region = { xOffset, yOffset, IMAGE_SIZE, IMAGE_SIZE },
    shadows = false,
    transparent_color_indexes = { 255 },
  }
end

return leader_heads
