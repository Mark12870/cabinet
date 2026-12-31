local directory = os.getenv("CABINET_TAKE_DIRECTORY")
local effect = os.getenv("CABINET_TAKE_EFFECT")
local analysis = tonumber(os.getenv("CABINET_TAKE_ANALYSIS"))
local scan = tonumber(os.getenv("CABINET_TAKE_SCAN"))
local watch = tonumber(os.getenv("CABINET_TAKE_WATCH") or "0")
local result = io.open(directory .. "/result.txt", "w")

local function say(text)
  result:write(text .. "\n")
  result:flush()
end

reaper.GetSetProjectInfo_String(0, "RECORD_PATH", directory, true)
reaper.InsertTrackAtIndex(0, true)
reaper.SetOnlyTrackSelected(reaper.GetTrack(0, 0))
reaper.SetEditCurPos(0, false, false)
reaper.InsertMedia(directory .. "/input.wav", 0)
local item = reaper.GetMediaItem(0, 0)
local started = reaper.time_precise()
local attached
local take

local function quit()
  reaper.Main_SaveProject(0, false)
  say("done")
  reaper.Main_OnCommand(40004, 0)
end

local function render()
  reaper.SelectAllMediaItems(0, false)
  reaper.SetMediaItemSelected(item, true)
  reaper.Main_OnCommand(40209, 0)
  local source = reaper.GetMediaItemTake_Source(reaper.GetActiveTake(item))
  say("rendered " .. reaper.GetMediaSourceFileName(source, ""))
  quit()
end

local watched
local last
local longest = 0

local function marked(name)
  local marker = io.open(directory .. "/" .. name, "r")
  if marker then
    marker:close()
  end
  return marker ~= nil
end

local dragging = false
local released

local function watching()
  local now = reaper.time_precise()
  if not dragging and marked("dragging") then
    dragging = true
    longest = 0
    last = now
  end
  longest = math.max(longest, now - last)
  last = now
  if not released and marked("released") then
    released = now
  end
  local settled = released and now - released > 2
  if not settled and now - watched < watch then
    reaper.defer(watching)
    return
  end
  say(string.format("stall %.3f", longest))
  render()
end

local function analysed()
  if reaper.time_precise() - attached < analysis then
    reaper.defer(analysed)
    return
  end
  if watch > 0 then
    watched = reaper.time_precise()
    last = watched
    say("watching")
    reaper.defer(watching)
    return
  end
  render()
end

local function attach()
  local index = reaper.TakeFX_AddByName(take, effect, -1)
  if index >= 0 then
    say("attached")
    reaper.TakeFX_Show(take, index, 3)
    attached = reaper.time_precise()
    reaper.defer(analysed)
  elseif reaper.time_precise() - started > scan then
    say("missing")
    quit()
  else
    reaper.defer(attach)
  end
end

if item then
  take = reaper.GetActiveTake(item)
  reaper.defer(attach)
else
  say("no item")
  quit()
end
