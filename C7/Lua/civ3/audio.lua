-- Base paths
local SOUNDS = "Sounds/"
local MENU = SOUNDS .. "Menu/"
local AMBIENCE = SOUNDS .. "Ambience Sfx/"

-- Audio definitions
local audio = {}

audio.ambience = {
  oriole = AMBIENCE .. "Oriole.wav"
}

audio.buttons = {
  button_1 = SOUNDS .. "Button1.wav",
  button_ok = SOUNDS .. "Button OK.wav",
  --[=====[ 
    There is also another Cancel sfx called 'Button Cancel .wav', 
    but it's exactly the same size as this one,
    and it also sounds exactly the same to me, 
    so I just chose this one for the Cancel UI sfx.
    The gap at the end of the name is intentional.
  --]=====]
  button_cancel = SOUNDS .. "ButtonCancelX .wav",
}

audio.extra = {
  warrior = {
    victory = SOUNDS .. "QualeWarriorVictory.wav"
  }
}

audio.menu = {
  main_menu_1 = MENU .. "Menu1.mp3"
}

-- The music of the game, by era and culture group. The first track of an era
-- is the one of the player's own culture group, the others follow it.
-- "common" tracks belong to no culture.
local BUILD = SOUNDS .. "build/"
audio.music = {
  ancient = {
    American = BUILD .. "ancient/AncNAfull.mp3",
    European = BUILD .. "ancient/AncECfull.mp3",
    Mediterranean = BUILD .. "ancient/AncGRfull.mp3",
    ["Mid East"] = BUILD .. "ancient/AncMEFull.mp3",
    Asian = BUILD .. "ancient/AncORfull.mp3",
  },
  middle = {
    American = BUILD .. "Middle Ages/MidNAFull.mp3",
    European = BUILD .. "Middle Ages/MidECFull.mp3",
    Mediterranean = BUILD .. "Middle Ages/MidGRFull.mp3",
    ["Mid East"] = BUILD .. "Middle Ages/MidMEFull.mp3",
    Asian = BUILD .. "Middle Ages/MidORFull.mp3",
  },
  industrial = {
    European = BUILD .. "IndModern/IndECFull.mp3",
    Mediterranean = BUILD .. "IndModern/IndGRFull.mp3",
    ["Mid East"] = BUILD .. "IndModern/IndMEFull.mp3",
    Asian = BUILD .. "IndModern/IndORFull.mp3",
    common = BUILD .. "IndModern/StarsFull.mp3",
  },
  modern = {
    common = BUILD .. "IndModern/StarsFull.mp3",
    common_2 = BUILD .. "IndModern/Techno MixFull.mp3",
    common_3 = BUILD .. "IndModern/SmashFull.mp3",
  },
}

audio.popups = {
  advisor = SOUNDS .. "PopupAdvisor.wav",
  console = SOUNDS .. "PopupConsole.wav",
  info = SOUNDS .. "PopupInfo.wav"
}

return audio
