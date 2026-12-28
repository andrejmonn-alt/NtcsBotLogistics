-- NTCS Bot Logistics: the bots beside «NT Casualties Medical Overhaul» (Workshop 3843588491).
-- That mod turns the players' treatments into minigames and applies a bot's treatment itself, on top of the one Neurotrauma has already
-- applied to the same use: a bot's drug, blood bag or suture acted twice, and one aimed at the torso could land on another limb.
-- Here a bot's treatment is let through untouched, so it acts once and where the medic aimed. The players' minigames are not changed.
-- Without that mod this file does nothing.

local function isBot(character)
    if character == nil then return false end
    local ok, bot = pcall(function() return character.IsAIControlled end)
    return ok and bot == true
end

-- The bot in whose hands or pockets the item is.
local function heldByBot(item)
    if item == nil then return false end
    local ok, bot = pcall(function()
        local owner = item.GetRootInventoryOwner()
        return owner ~= nil and LuaUserData.IsTargetType(owner, "Barotrauma.Character") and owner.IsAIControlled
    end)
    return ok and bot == true
end

local function step_aside()
    if type(CUMed) ~= "table" or type(CUMed.Hooks) ~= "table" then return end
    local hooks = CUMed.Hooks
    if hooks.NtcsBotsPassed then return end
    local bypassed, apply = hooks.IsBypassed, hooks.OnItemApplyTreatment
    if type(bypassed) ~= "function" or type(apply) ~= "function" then return end
    hooks.NtcsBotsPassed = true
    hooks.IsBypassed = function(item) return bypassed(item) or heldByBot(item) end
    hooks.OnItemApplyTreatment = function(item, user, target, limb)
        if Game.IsMultiplayer and isBot(user) then return nil end
        return apply(item, user, target, limb)
    end
end

-- Whichever of the two mods loads first.
step_aside()
Timer.Wait(step_aside, 2000)
Hook.Add("roundStart", "NtcsLogistics.CUMedBots", step_aside)
