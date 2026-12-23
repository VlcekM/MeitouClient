using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// Clean-room 1:1 KenshiLua compatibility API bindings backed by <see cref="ILuaWorldBridge"/>.
/// </summary>
public static class KenshiLuaApi
{
    /// <summary>
    /// Pure-Lua 5.2 prelude installed into each KenshiLua mod sandbox.
    /// </summary>
    public const string PreludeLua = """
-- Lua 5.1 compatibility shims + safe wall clock & mod-scoped read-only io.open
unpack = unpack or table.unpack
bit = bit or bit32
os = os or {}
os.clock = function() return __kl_clock() end
os.date = function(fmt) return __kl_date(fmt) end
os.time = function() return math.floor(__kl_unix_time()) end
os.execute = function() return nil, "sandbox", 1 end
io = io or {}
io.open = function(path, mode)
  if mode ~= nil and mode ~= "r" and mode ~= "rb" then return nil, "read-only" end
  local content = __kl_read_mod_file(tostring(path or ""))
  if content == nil then return nil, "not found" end
  local pos = 1
  return {
    read = function(_, fmt)
      if pos > #content then return nil end
      if fmt == "*a" or fmt == "a" then
        local s = content:sub(pos); pos = #content + 1; return s
      end
      local nl = content:find("\n", pos, true)
      if nl then
        local line = content:sub(pos, nl - 1):gsub("\r$", "")
        pos = nl + 1
        return line
      end
      local s = content:sub(pos):gsub("\r$", ""); pos = #content + 1; return s
    end,
    lines = function(self)
      return function() return self:read("*l") end
    end,
    close = function() return true end,
  }
end

-- KenshiLua lektor (handle container) shim
lektor = lektor or {}
function lektor.new(_)
  local list = {}
  function list:push(v) self[#self + 1] = v end
  function list:size() return #self end
  return list
end

-- Common KenshiLua enums
itemType = itemType or {
  BUILDING = 1, CHARACTER = 2, WEAPON = 3, ARMOUR = 4, ITEM = 5,
  ANIMAL_CHARACTER = 6, CONTAINER = 7, TOWN = 8, DOOR = 9, RACE = 10,
}
SpecialTypes = SpecialTypes or { GATE = 1, DOOR = 2, WALL = 3, HOUSE = 4 }
RobotLimbs = RobotLimbs or { LEFT_ARM = 0, RIGHT_ARM = 1, LEFT_LEG = 2, RIGHT_LEG = 3 }
LimbState = LimbState or { LIMB_ORIGINAL = 0, LIMB_STUMP = 1, LIMB_REPLACED = 2, LIMB_CRUSHED = 3 }
WaterState = WaterState or { NO_WATER = 0, SHALLOW = 1, DEEP = 2 }
GroundType = GroundType or { SAND = 0, GRASS = 1, MUD = 2, DIRT = 3, ROCK = 4 }
BuildingClassType = BuildingClassType or { NORMAL = 0, FARM = 1, WALL = 2, GATE = 3, HOUSE = 4 }

-- Event / Handler registry (registerHandler / unregisterHandler + Events.on / off)
local __kl_handlers = {}
local __kl_next_id = 0

function registerHandler(eventName, fn)
  assert(type(eventName) == "string" and type(fn) == "function", "registerHandler(eventName, fn) expects string and function")
  __kl_next_id = __kl_next_id + 1
  local id = __kl_next_id
  local list = __kl_handlers[eventName]
  if not list then list = {}; __kl_handlers[eventName] = list end
  list[#list + 1] = { id = id, fn = fn }
  return id
end

function unregisterHandler(id)
  if type(id) ~= "number" then return false end
  for _, list in pairs(__kl_handlers) do
    for i = 1, #list do
      if list[i].id == id then
        table.remove(list, i)
        return true
      end
    end
  end
  return false
end

Events = {
  on = function(ev, fn) return registerHandler(ev, fn) end,
  off = function(ev, id) return unregisterHandler(id or ev) end,
}

function __kl_dispatch(eventName, a, b, c)
  local list = __kl_handlers[eventName]
  if not list then return 0 end
  local ran = 0
  local copy = {}
  for i = 1, #list do copy[i] = list[i] end
  for i = 1, #copy do
    local ok, err = pcall(copy[i].fn, a, b, c)
    ran = ran + 1
    if not ok then KenshiLua.log("[error:" .. tostring(eventName) .. "] " .. tostring(err)) end
  end
  return ran
end

local TimeStampMT = {
  __index = {
    getTotalHours = function(self) return self._hours or 0 end,
    getTotalDays  = function(self) return math.floor((self._hours or 0) / 24) end,
    getHours      = function(self) return math.floor((self._hours or 0) % 24) end,
    getMinutes    = function(self) return math.floor(((self._hours or 0) % 1) * 60) end,
  }
}

local function __kl_wrap_body_part(raw, slot, gen)
  local methods = {
    maxHealth = function() return raw.max_hp or 100 end,
    isRobotic = function() return raw.robotic == true end,
  }
  return setmetatable({}, {
    __index = function(_, k)
      if k == "_maxHealth" then return raw.stored_max_hp or raw.max_hp or 100 end
      local m = methods[k]
      if m ~= nil then return m end
      return raw[k]
    end,
    __newindex = function(_, k, v)
      if k == "_maxHealth" and type(v) == "number" then
        raw.stored_max_hp = v
        raw.max_hp = v
        if slot ~= nil then
          __kl_med_set_part(slot, gen or 0, raw.part_index or 0, v, nil)
        end
      elseif k == "flesh" and type(v) == "number" then
        raw.flesh = v
        if slot ~= nil then
          __kl_med_set_part(slot, gen or 0, raw.part_index or 0, nil, v)
        end
      else
        raw[k] = v
      end
    end
  })
end

local CharSetMT = {
  __pairs = function(self)
    local i = 0
    return function()
      i = i + 1
      local v = self[i]
      if v ~= nil then return v, true end
      return nil
    end
  end
}

local HandleMT = {
  __index = {
    isValid = function(self)
      if self.building then return #tostring(self.building) > 0 end
      return self.slot ~= nil and self.slot >= 0 and self.gen ~= nil
    end,
    toString = function(self)
      if self.building then return tostring(self.building) end
      return tostring(self.slot) .. ":" .. tostring(self.gen)
    end,
    getCharacter = function(self)
      local c = __kl_char_by_id(self.slot, self.gen)
      return c and __kl_wrap_char(c) or nil
    end,
    getBuilding = function(self)
      if not self.building then return nil end
      local b = __kl_building_by_id(self.building, self.furniture == true)
      return b and __kl_wrap_building(b) or nil
    end,
  }
}

function getGlobalConstants()
  return { MAX_SQUAD_SIZE = 20, MAX_FACTION_SIZE = 30 }
end

function getRootObjectFactory()
  return {
    create = function(_, data, pos) return { handle = setmetatable({}, HandleMT), data = data, pos = pos } end,
    createRandomCharacter = function(_, faction, pos, platoon, template, home, age)
      if type(faction) ~= "table" or type(pos) ~= "table" then return nil end
      if home ~= nil and (type(home) ~= "table" or not (home.building or home.id)) then return nil end
      if platoon ~= nil and (type(platoon) ~= "table" or platoon.squad_id == nil) then return nil end
      if template ~= nil and (type(template) ~= "table" or not (template.stringID or template.id)) then return nil end
      if age == nil then age = 0 end
      local record = template and (template.stringID or template.id)
      local homeId = home and (home.building or home.id)
      local slot, gen = __kl_spawn_character(faction.id, platoon and platoon.squad_id, record, pos.x, pos.y, pos.z, age, homeId)
      if slot == nil then return nil end
      return { handle = setmetatable({ slot = slot, gen = gen }, HandleMT) }
    end,
  }
end

local FactionMT = {
  __index = {
    isThePlayer = function(self) return self.is_player == true end,
    getId       = function(self) return self.id or -1 end,
    isEnemy     = function(self, other)
      local oid = type(other) == "table" and other.id or other
      if type(oid) ~= "number" then return false end
      return __kl_faction_enemy(self.id or -1, oid)
    end,
  }
}

local function __kl_make_faction(id, isPlayer)
  return setmetatable({
    id = id or -1,
    is_player = isPlayer == true,
    relations = {
      isAlly = function(_, f) return __kl_faction_is_ally(type(f) == "table" and f.id or f) end,
      getFactionRelation = function(_, f) return __kl_faction_relation(type(f) == "table" and f.id or f) end,
    }
  }, FactionMT)
end

local ItemMT = {
  __index = {
    getModelName = function(self) return self.name or self.record or "" end,
    getName      = function(self) return self.name or self.record or "" end,
  }
}

local CharMethods = {
  getName            = function(self) return self.name end,
  setName            = function(self, name)
    if __kl_char_rename(self.slot, self.gen, name) then self.name = name end
  end,
  isSlave            = function(self) return self.slave_state end,
  isKidnapped        = function(self) return self.kidnapped end,
  isPrisonerFreeToGo = function(self) return self.free_to_go end,
  getPos             = function(self) return { x = self.x, y = self.y, z = self.z } end,
  getPosition        = function(self) return { x = self.x, y = self.y, z = self.z } end,
  getFaction         = function(self) return __kl_make_faction(self.faction, self.is_player) end,
  isPlayerCharacter  = function(self) return self.is_player == true end,
  isUnconscious      = function(self) return self.unconcious == true end,
  isUnconcious       = function(self) return self.unconcious == true end,
  isLiterallyUnconciousNotPretending = function(self) return self.unconcious == true end,
  isDead             = function(self) return self.dead == true end,
  isCrippled         = function(self) return false end,
  isFleeing          = function(self) return false end,
  isAnimal           = function(self)
    if self.is_animal == true then return { age = self.age or 1.0 } end
    return false
  end,
  isFemale           = function(self) return self.is_female == true end,
  isHuman            = function(self) return self.is_human ~= false end,
  setRace            = function(self, target)
    local tid = type(target) == "table" and (target.stringID or target.id) or tostring(target or "")
    if #tid == 0 then return false end
    rawset(self, "race_string_id", tid)
    if type(target) == "table" and type(target.name) == "string" and #target.name > 0 then
      rawset(self, "race_id", target.name)
    end
    local cached = rawget(self, "_appearance")
    if cached and cached.appearanceData and cached.appearanceData._lists then
      cached.appearanceData._lists["race"] = { tid }
    end
    return __kl_char_set_race(self.slot, self.gen or 0, tid)
  end,
  isEnemy            = function(self, other)
    if type(other) ~= "table" or other.slot == nil or self.slot == nil then return false end
    return __kl_char_is_enemy(self.slot, self.gen or 0, other.slot, other.gen or 0)
  end,
  inCombat           = function(self) return self.in_combat == true end,
  isIndoors          = function(self) return false end,
  isUnique           = function(self) return false end,
  isATrader          = function(self) return self.is_trader == true end,
  getHealth          = function(self) return self.hp or 0 end,
  getSquadId         = function(self) return self.squad_id or -1 end,
  getWaterLevel      = function(self) return 0 end,
  getOrientation     = function(self) return { w = 1, x = 0, y = 0, z = 0 } end,
  getGameData        = function(self) return { id = self.template_id or self.name, stringID = self.template_id or "", name = self.name } end,
  getCharBody        = function(self) return { getPosition = function() return self:getPosition() end } end,
  getPlatoon         = function(self)
    local size = self.squad_size
    return {
      squad_id = self.squad_id,
      getSquadSize = function() return __kl_squad_size(self.squad_id) or size end,
      getCharactersInArea = function() return {} end,
    }
  end,
  getAppearance      = function(self)
    local cached = rawget(self, "_appearance")
    if cached then return cached end
    local raw = __kl_char_appearance(self.slot, self.gen or 0) or {}
    local fdata = raw.fdata or {}
    local sdata = raw.sdata or {}
    local bdata = raw.bdata or {}
    local vecdata = raw.vecdata or {}
    local lists = raw.lists or {}
    local ad = {
      fdata = fdata,
      sdata = sdata,
      bdata = bdata,
      vecdata = vecdata,
      _lists = lists,
      clearList = function(_, listName)
        if type(listName) == "string" then lists[listName] = {} end
      end,
      addToList = function(_, listName, targetId)
        if type(listName) == "string" and type(targetId) == "string" then
          local l = lists[listName]
          if not l then l = {}; lists[listName] = l end
          l[#l + 1] = targetId
        end
      end,
      getGameDataReferenceObject = function(_, listName, targetId)
        return { list = listName, id = targetId, ptr = nil }
      end,
    }
    local function flush()
      return __kl_char_set_appearance(self.slot, self.gen or 0, fdata, sdata, bdata, vecdata, lists)
    end
    local appStore = {
      appearanceData = ad,
      updatedAppearanceData = false,
      raceData = nil,
      reload = function() return flush() end,
      createBody = function() return flush() end,
    }
    local app = setmetatable({}, {
      __index = appStore,
      __newindex = function(_, ak, av)
        appStore[ak] = av
        if ak == "updatedAppearanceData" and av == true then
          flush()
        end
      end,
    })
    rawset(self, "_appearance", app)
    return app
  end,
  getAppearanceData  = function(self) return self:getAppearance().appearanceData end,
  getInventory       = function(self)
    local raw = __kl_char_items(self.slot, self.gen)
    for i = 1, #raw do setmetatable(raw[i], ItemMT) end
    raw.getAllItems = function() return raw end
    return raw
  end,
  getMedical         = function(self) return self.medical end,
  say                = function(self, msg) return __kl_floater(self.x, self.y + 18, self.z, tostring(msg or "")) end,
  giveItem           = function(self, rec, count)
    local id = type(rec) == "table" and (rec.id or rec.name) or rec
    return __kl_item_give(self.slot, self.gen, tostring(id or ""), count or 1)
  end,
  removeItem         = function(self, rec, count)
    local id = type(rec) == "table" and (rec.id or rec.name) or rec
    return __kl_item_remove(self.slot, self.gen, tostring(id or ""), count or 1)
  end,
}

local CharMT = {
  __index = function(self, k)
    local m = CharMethods[k]
    if m ~= nil then return m end
    if k == "handle" then
      local h = setmetatable({ slot = self.slot, gen = self.gen }, HandleMT)
      rawset(self, "handle", h)
      return h
    end
    if k == "inWhat" then
      return setmetatable({ building = self.in_what, furniture = true }, HandleMT)
    end
    if k == "medical" then
      local rawParts = rawget(self, "parts") or {}
      local anat = {}
      for i = 1, #rawParts do
        anat[i] = __kl_wrap_body_part(rawParts[i], self.slot, self.gen or 0)
      end
      local maxB = rawget(self, "max_blood") or 100
      local medStore = {
        anatomy = anat,
        unconcious = rawget(self, "unconcious") == true,
        dead = rawget(self, "dead") == true,
        blood = rawget(self, "blood") or maxB,
        knockoutTimer = self.knockout_timer,
        knockoutForceTimer = function(med, seconds) med.knockoutTimer = seconds end,
        hunger = 3.0,
        fed = 0.0,
        stats = { _toughness = rawget(self, "toughness") or 1, ageMult = 1 },
        getMaxBlood = function() return maxB end,
        getPartCount = function() return #anat end,
        amputate = function(_, limbEnum)
          return __kl_med_amputate(self.slot, self.gen, tonumber(limbEnum) or 0)
        end,
      }
      local med = setmetatable({}, {
        __index = medStore,
        __newindex = function(_, mk, mv)
          if mk == "knockoutTimer" then
            if __kl_med_knockout_timer(self.slot, self.gen, mv) then medStore.knockoutTimer = mv end
          elseif mk == "blood" and type(mv) == "number" then
            medStore.blood = mv
            __kl_med_set_blood(self.slot, self.gen, mv)
          elseif mk == "fed" and type(mv) == "number" then
            local delta = mv - (medStore.fed or 0)
            medStore.fed = mv
            __kl_med_add_fed(self.slot, self.gen, delta)
          else
            medStore[mk] = mv
          end
        end
      })
      rawset(self, "medical", med)
      return med
    end
    if k == "stats" then
      local cached = rawget(self, "_stats_proxy")
      if cached then return cached end
      local rawStats = __kl_char_stats(self.slot, self.gen or 0) or { _toughness = rawget(self, "toughness") or 1 }
      local st = setmetatable({}, {
        __index = function(_, sk)
          if sk == "toughness" then return function() return rawStats._toughness or 1 end end
          return rawStats[sk]
        end,
        __newindex = function(_, sk, sv)
          if type(sk) == "string" and type(sv) == "number" then
            rawStats[sk] = sv
            __kl_char_set_stat(self.slot, self.gen or 0, sk, sv)
          else
            rawStats[sk] = sv
          end
        end,
      })
      rawset(self, "_stats_proxy", st)
      return st
    end
    if k == "myRace" then return { data = { name = rawget(self, "race_id") or "", stringID = rawget(self, "race_string_id") or "" } } end
    if k == "movement" then
      return { isIdle = function() return rawget(self, "in_combat") ~= true end, isStandingOnSomething = function() return nil end }
    end
    if k == "crimes" then
      local b = rawget(self, "bounty") or 0
      return { getTotalBounty = function() return b end }
    end
    if k == "data" then
      return { stringID = rawget(self, "template_id") or "", name = rawget(self, "name") or "" }
    end
    if k == "platoon" then
      if rawget(self, "is_trader") == true then return { me = { squadTemplate = "trader" } } end
      return nil
    end
    if k == "_isEngagedWithAPlayer" then
      return rawget(self, "in_combat") == true and rawget(self, "is_player") ~= true
    end
    return nil
  end
}

function __kl_wrap_char(c) return c and setmetatable(c, CharMT) or nil end

local function __kl_gd_number(v)
  local n = tonumber(v)
  if n == nil then error("number expected, got " .. type(v), 3) end
  return n
end

-- How a value written to each of a GameData's typed maps is read, by the map's name, as KenshiLua reads it.
local GameDataTypes = {
  sdata = function(v)
    if type(v) ~= "string" and type(v) ~= "number" then error("string expected, got " .. type(v), 3) end
    return tostring(v)
  end,
  idata = function(v)
    local n = __kl_gd_number(v)
    return n < 0 and math.ceil(n) or math.floor(n)
  end,
  fdata = __kl_gd_number,
  bdata = function(v) return v ~= nil and v ~= false end,
  vecdata = function(v)
    if type(v) ~= "table" then error("Vector3 expected, got " .. type(v), 3) end
    return { x = tonumber(v.x) or 0, y = tonumber(v.y) or 0, z = tonumber(v.z) or 0 }
  end,
}

local GameDataMapMethods = {
  size = function(self)
    local n = 0
    for _ in pairs(rawget(self, "_v")) do n = n + 1 end
    return n
  end,
  has = function(self, k) return rawget(self, "_v")[tostring(k)] ~= nil end,
  remove = function(self, k)
    local had = self:has(k)
    self[k] = nil
    return had
  end,
  clear = function(self) rawset(self, "_v", {}) end,
  toTable = function(self)
    local copy = {}
    for k, v in pairs(rawget(self, "_v")) do copy[k] = v end
    return copy
  end,
}

-- One typed map: text keys, a value read as the map's type, nil removes. A method hides a key of its name, as in KenshiLua.
local GameDataMapMT = {
  __index = function(self, k)
    local method = GameDataMapMethods[k]
    if method ~= nil then return method end
    return rawget(self, "_v")[tostring(k)]
  end,
  __newindex = function(self, k, v)
    if v ~= nil then v = GameDataTypes[rawget(self, "_type")](v) end
    rawget(self, "_v")[tostring(k)] = v
  end,
  __len = function(self) return self:size() end,
  __pairs = function(self) return next, self:toTable(), nil end,
}

-- KenshiLua's add and addString into the typed maps; and Meitou's own get / set methods, which keep one value a key apart from the maps. Their
-- keys are text like the maps' (5 and "5" are one key): a save gives a key back as text.
local GameDataMethods = {
  add = function(self, k, v)
    if type(v) == "table" then self.vecdata[k] = v
    elseif type(v) == "boolean" then self.bdata[k] = v
    elseif type(v) ~= "number" then error("Argument 3 to add must be Vector3, boolean, int, or float", 2)
    elseif v == math.floor(v) then self.idata[k] = v
    else self.fdata[k] = v end
  end,
  addString = function(self, k, v) self.sdata[k] = v end,
  getString = function(self, k, def) local v = self._d[tostring(k)]; return v ~= nil and tostring(v) or (def or "") end,
  setString = function(self, k, v) self._d[tostring(k)] = tostring(v or "") end,
  getNumber = function(self, k, def) local v = tonumber(self._d[tostring(k)]); return v ~= nil and v or (def or 0) end,
  setNumber = function(self, k, v) self._d[tostring(k)] = tonumber(v) or 0 end,
  getBool   = function(self, k, def) local v = self._d[tostring(k)]; if v == nil then return def == true end; return v == true end,
  setBool   = function(self, k, v) self._d[tostring(k)] = (v == true) end,
  has       = function(self, k) return self._d[tostring(k)] ~= nil end,
  toTable   = function(self) return self._d end,
}

local GameDataMT = {
  __index = function(self, k) return GameDataMethods[k] or rawget(self, "_maps")[k] end,
  -- A typed map assigned whole is copied into this GameData's own, so it is saved with it.
  __newindex = function(self, k, v)
    local map = rawget(self, "_maps")[k]
    if map == nil then rawset(self, k, v) return end
    if type(v) ~= "table" then error("map expected, got " .. type(v), 2) end
    local values = v.toTable ~= nil and v:toTable() or v
    map:clear()
    for name, value in pairs(values) do map[name] = value end
  end,
}

-- A GameData holding what __kl_gamedata_raw gave for an earlier one; empty for nil.
local function __kl_make_gamedata(raw)
  if type(raw) ~= "table" then raw = {} end
  local maps = {}
  for name in pairs(GameDataTypes) do
    local values = raw[name]
    maps[name] = setmetatable({ _type = name, _v = type(values) == "table" and values or {} }, GameDataMapMT)
  end
  return setmetatable({ _d = type(raw.values) == "table" and raw.values or {}, _maps = maps }, GameDataMT)
end

-- What a GameData holds as plain tables, the empty ones left out; nil for an empty GameData.
local function __kl_gamedata_raw(gd)
  local raw = {}
  if next(gd._d) ~= nil then raw.values = gd._d end
  for name, map in pairs(rawget(gd, "_maps")) do
    local values = map:toTable()   -- without the removed keys, which the table itself still lists
    if next(values) ~= nil then raw[name] = values end
  end
  if next(raw) == nil then return nil end
  return raw
end

-- Hands the mod's load handlers a GameData of what its serialise handlers wrote (nil: an empty one).
function __kl_gamedata_load(raw)
  local gd = __kl_make_gamedata(raw)
  __kl_dispatch("onPlayerLoadFromSerialise", getGameWorld().player, gd)
  __kl_dispatch("PlayerInterface::loadFromSerialise", getGameWorld().player, gd)
end

-- What the mod's serialise handlers write into a new GameData, as plain tables; nil when they write nothing.
function __kl_gamedata_serialise()
  local gd = __kl_make_gamedata(nil)
  __kl_dispatch("onPlayerSerialise", getGameWorld().player, gd)
  __kl_dispatch("PlayerInterface::serialise", getGameWorld().player, gd)
  return __kl_gamedata_raw(gd)
end

local OperatorMethods = {
  size = function(self) return #self end,
  toTable = function(self)
    local copy = {}
    for i = 1, #self do copy[i] = self[i] end
    return copy
  end,
  has = function(self, handle)
    for i = 1, #self do
      if handle.slot == self[i].slot and handle.gen == self[i].gen then return true end
    end
    return false
  end,
}
local OperatorSetMT = {
  __pairs = CharSetMT.__pairs,
  __index = function(self, key)
    if type(key) == "table" then return OperatorMethods.has(self, key) end
    return OperatorMethods[key]
  end,
}

local BuildingMethods = {
  getUseableStuff               = function(self)
    if not self.operators then return nil end
    for i = 1, #self.operators do setmetatable(self.operators[i], HandleMT) end
    return { currentOperators = setmetatable(self.operators, OperatorSetMT) }
  end,
  getId                         = function(self) return self.building or self.id end,
  getName                       = function(self) return self.name or self.building or self.id end,
  getPos                        = function(self) return { x = self.x, y = self.y, z = self.z } end,
  getPosition                   = function(self) return { x = self.x, y = self.y, z = self.z } end,
  getDoorPosition               = function(self) return { x = self.x, y = self.y, z = self.z } end,
  getDoor                       = function(self) return self end,
  getBuildState_ActualNonShared = function(self) return { isComplete = true } end,
  getGameData                   = function(self)
    local id = self.record or self.building or self.id
    return { id = id, stringID = id, name = self:getName(), type = itemType.BUILDING }
  end,
  getFaction                    = function(self) return __kl_make_faction(self.owner or -1, self.is_player) end,
  isPlayer                      = function(self) return self.is_player == true end,
  isGate                        = function(self) return self.is_gate == true end,
  isOpen                        = function(self) return (self.open_amount or 0) > 0.5 or self.motion == "open" or self.motion == "opening" end,
  isLocked                      = function(self) return self.locked == true end,
  isBroken                      = function(self) return self.broken == true end,
  openDoor                      = function(self) return __kl_door_open(self.building or self.id, true) end,
  closeDoor                     = function(self) return __kl_door_open(self.building or self.id, false) end,
  setOpen                       = function(self, v) return __kl_door_open(self.building or self.id, v == true) end,
  setLocked                     = function(self, v) return __kl_door_lock(self.building or self.id, v == true) end,
  lockDoor                      = function(self) return __kl_door_lock(self.building or self.id, true) end,
  unlockDoor                    = function(self) return __kl_door_lock(self.building or self.id, false) end,
}

local BuildingMT = {
  __index = function(self, k)
    local m = BuildingMethods[k]
    if m ~= nil then return m end
    if k == "handle" then
      local h = setmetatable({ building = self.building or self.id, furniture = self.operators ~= nil }, HandleMT)
      rawset(self, "handle", h)
      return h
    end
    return nil
  end
}

function __kl_wrap_building(b) return b and setmetatable(b, BuildingMT) or nil end

local CameraMT = {
  __index = {
    getPosition        = function(self) return { x = self.x, y = self.y, z = self.z } end,
    getCameraPos       = function(self) return { x = self.x, y = self.y, z = self.z } end,
    getForward         = function(self) return { x = self.fx, y = self.fy, z = self.fz } end,
    getFacingDirection = function(self) return { x = self.fx, y = self.fy, z = self.fz } end,
    getCenter          = function(self) return { x = self.x + self.fx * 20, y = self.y + self.fy * 20, z = self.z + self.fz * 20 } end,
    getYaw             = function(self) return self.yaw or 0 end,
    getPitch           = function(self) return self.pitch or 0 end,
    getFov             = function(self) return self.fov or 60 end,
    project            = function(self, x, y, z) return __kl_cam_project(x, y, z) end,
    isVisible          = function(self, pos)
      if type(pos) ~= "table" then return false end
      local p = __kl_cam_project(pos.x or 0, pos.y or 0, pos.z or 0)
      return p ~= nil and p.visible == true
    end,
  }
}

-- Meitou extras: read-only presentation queries, no simulation state.
camera = {}

-- The pixel position of a world point in the current viewport and whether it is on screen; nil without a camera or behind it.
function camera.worldToScreen(x, y, z)
  if type(x) ~= "number" or type(y) ~= "number" or type(z) ~= "number" then return nil end
  local p = __kl_cam_project(x, y, z)
  if p == nil or p.dist == nil or p.dist <= 0.1 then return nil end
  local w, h = __kl_view_size()
  return p.x * w, p.y * h, p.visible == true
end

input = {}

-- Whether the named key (a Meitou key name such as "LeftShift" or "O") is held; false for an unknown name or while typing.
function input.isKeyDown(name)
  if type(name) ~= "string" then return false end
  return __kl_key_down(name) == true
end

-- This mod's own settings, kept with the code mods' settings; register shows them on Settings > Mods.
settings = {}

-- The value under key, or default when there is none.
function settings.get(key, default)
  local v = __kl_settings_get(key)
  if v == nil then return default end
  return v
end

-- Sets the value under key (a boolean, a number or a short string): true, or false and why not.
function settings.set(key, value) return __kl_settings_set(key, value) end

-- Shows the declared settings on Settings > Mods: true, or false and why not.
function settings.register(schema) return __kl_settings_register(schema) end

local CharListMT = {
  __index = {
    size = function(self) return #self end,
  }
}

local PlayerInterfaceMT = {
  __index = function(self, k)
    if k == "money" then return __kl_player_cats() or 0 end
    if k == "selected" then return __kl_selected_name() end
    if k == "camera" then return getGameWorld():getCamera() end
    if k == "getCamera" then return function() return getGameWorld():getCamera() end end
    if k == "getCharacterEditMode" then return function() return false end end
    if k == "isEnemy" then return function(_, c) return type(c) == "table" and c.is_enemy == true end end
    if k == "playerCharacters" then
      local list = getGameWorld():getCharacterUpdateList()
      local out = {}
      for i = 1, #list do if list[i].is_player == true then out[#out + 1] = list[i] end end
      return setmetatable(out, CharListMT)
    end
    if k == "getAllPlayerCharacters" then return function() return self.playerCharacters end end
    if k == "selectedObject" or k == "selectedCharacter" then
      local sel = __kl_selected_name()
      if not sel then return nil end
      local list = getGameWorld():getCharacterUpdateList()
      for i = 1, #list do if list[i].name == sel then return list[i].handle end end
      return nil
    end
    if k == "getSelectedCharacters" then
      return function()
        local sel = __kl_selected_name()
        if not sel then return {} end
        local list = getGameWorld():getCharacterUpdateList()
        local out = {}
        for i = 1, #list do if list[i].name == sel then out[#out + 1] = list[i] end end
        return out
      end
    end
    if k == "getFaction" then return function() return __kl_make_faction(__kl_player_faction(), true) end end
    return nil
  end
}
local __kl_player_singleton = setmetatable({}, PlayerInterfaceMT)
function getPlayerInterface() return __kl_player_singleton end

local GameWorldMT = {
  __index = function(self, k)
    if k == "activeMods" then return __kl_active_mods() end
    if k == "paused" then return false end
    if k == "player" then return __kl_player_singleton end
    if k == "gamedata" then
      return {
        getDataByName = function(_, name, kind)
          if type(name) ~= "string" or #name == 0 then return nil end
          return __kl_gamedata_by_name(name, kind)
        end,
        getData = function(_, stringId, kind)
          if type(stringId) ~= "string" or #stringId == 0 then return nil end
          return __kl_gamedata_by_id(stringId, kind)
        end,
      }
    end
    if k == "zoneMgr" then
      return {
        getZone = function(_, x, z) return { x = math.floor((x or 0) / 768), z = math.floor((z or 0) / 768) } end,
        getGroundType = function(_, _) return GroundType.DIRT end,
      }
    end
    if k == "getTimeStamp_inGameHours" then
      return function() return setmetatable({ _hours = __kl_game_hours() or 0 }, TimeStampMT) end
    end
    if k == "getCharacterUpdateList" then
      return function()
        local raw = __kl_chars()
        for i = 1, #raw do setmetatable(raw[i], CharMT) end
        return setmetatable(raw, CharSetMT)
      end
    end
    if k == "getBuildings" or k == "getDoors" then
      return function()
        local raw = __kl_doors()
        for i = 1, #raw do setmetatable(raw[i], BuildingMT) end
        return raw
      end
    end
    if k == "getObjectsWithinSphere" then
      return function(_, pos, radius, kind)
        local cx, cz = (pos and pos.x) or 0, (pos and (pos.z or pos.y)) or 0
        local r2 = (radius or 0) * (radius or 0)
        local out = {}
        if kind == itemType.BUILDING or kind == itemType.DOOR then
          local raw = __kl_doors()
          for i = 1, #raw do
            local d = raw[i]
            local dx, dz = d.x - cx, d.z - cz
            if dx * dx + dz * dz <= r2 then out[#out + 1] = setmetatable(d, BuildingMT) end
          end
        else
          local raw = __kl_chars()
          for i = 1, #raw do
            local c = raw[i]
            local dx, dz = c.x - cx, c.z - cz
            if dx * dx + dz * dz <= r2 then out[#out + 1] = setmetatable(c, CharMT) end
          end
        end
        return out
      end
    end
    if k == "getCamera" then
      return function()
        local c = __kl_camera()
        if not c then return nil end
        return setmetatable(c, CameraMT)
      end
    end
    if k == "isPaused" or k == "userPause" then return function() return false end end
    if k == "getFrameSpeedMultiplier" then return function() return 1.0 end end
    if k == "getAllPlayerCharacters" then return function() return __kl_player_singleton.playerCharacters end end
    if k == "getCharactersInArea" then return function(_, pos, radius) return self:getObjectsWithinSphere(pos, radius, itemType.CHARACTER) end end
    if k == "getNearestActiveCharacter" then
      return function(_, pos)
        local cx, cz = (pos and pos.x) or 0, (pos and (pos.z or pos.y)) or 0
        local raw = __kl_chars()
        local best, bestD = nil, math.huge
        for i = 1, #raw do
          local c = raw[i]
          local dx, dz = c.x - cx, c.z - cz
          local d = dx * dx + dz * dz
          if d < bestD then best, bestD = c, d end
        end
        return best and setmetatable(best, CharMT) or nil
      end
    end
    if k == "showPlayerAMessage" then return function(_, msg) KenshiLua.log(tostring(msg or "")) end end
    return nil
  end
}

local __kl_world_singleton = setmetatable({}, GameWorldMT)
function getGameWorld() return __kl_world_singleton end

SaveManager = {
  getSingleton = function()
    return {
      isLoading = function() return false end,
      isLoadingFromASaveGame = function() return false end,
      getCurrentSaveName = function() return "meitou" end,
    }
  end
}

-- Cooperative coroutine scheduler (Meitou.spawn / after / cancel / wait / waitFrames / waitUntil)
local __kl_tasks = {}
local __kl_task_next_id = 1
local __kl_task_max = 64

Meitou = {
  spawn = function(fn)
    if type(fn) ~= "function" then return nil end
    if #__kl_tasks >= __kl_task_max then
      KenshiLua.log("[error:task] task limit reached (" .. __kl_task_max .. ")")
      return nil
    end
    local id = __kl_task_next_id
    __kl_task_next_id = __kl_task_next_id + 1
    __kl_tasks[#__kl_tasks + 1] = { id = id, co = coroutine.create(fn), wait = nil, dead = false }
    return id
  end,
  after = function(seconds, fn)
    if type(fn) ~= "function" then return nil end
    local delay = tonumber(seconds) or 0
    return Meitou.spawn(function()
      if delay > 0 then Meitou.wait(delay) end
      fn()
    end)
  end,
  cancel = function(id)
    for i = 1, #__kl_tasks do
      if __kl_tasks[i].id == id and not __kl_tasks[i].dead then
        __kl_tasks[i].dead = true
        return true
      end
    end
    return false
  end,
  wait = function(seconds)
    local dur = tonumber(seconds) or 0
    if dur < 0 then dur = 0 end
    coroutine.yield({ kind = "time", rem = dur })
  end,
  waitFrames = function(frames)
    local n = math.floor(tonumber(frames) or 1)
    if n < 1 then n = 1 end
    coroutine.yield({ kind = "frames", rem = n })
  end,
  waitUntil = function(pred)
    if type(pred) ~= "function" then return end
    while not pred() do
      coroutine.yield({ kind = "frames", rem = 1 })
    end
  end,
  taskCount = function()
    local n = 0
    for i = 1, #__kl_tasks do
      if not __kl_tasks[i].dead then n = n + 1 end
    end
    return n
  end,
}

function __kl_step_tasks(dt)
  local stepDt = tonumber(dt) or 0.016
  local i = 1
  while i <= #__kl_tasks do
    local t = __kl_tasks[i]
    if t.dead or coroutine.status(t.co) == "dead" then
      table.remove(__kl_tasks, i)
    else
      local ready = true
      local w = t.wait
      if w ~= nil then
        if w.kind == "time" then
          w.rem = w.rem - stepDt
          if w.rem > 0 then ready = false end
        elseif w.kind == "frames" then
          w.rem = w.rem - 1
          if w.rem > 0 then ready = false end
        end
      end
      if ready then
        t.wait = nil
        local ok, yielded = coroutine.resume(t.co)
        if not ok then
          KenshiLua.log("[error:task] " .. tostring(yielded))
          t.dead = true
        elseif coroutine.status(t.co) == "dead" then
          t.dead = true
        elseif type(yielded) == "table" then
          t.wait = yielded
        end
      end
      if t.dead then
        table.remove(__kl_tasks, i)
      else
        i = i + 1
      end
    end
  end
end
""";

    /// <summary>
    /// Installs the KenshiLua API bindings into <paramref name="sandbox"/>: the host callbacks first, then the prelude that builds the API on them.
    /// </summary>
    public static void Install(
        LuaSandbox sandbox,
        string modId,
        string? modFolder,
        ILuaWorldBridge bridge,
        Func<IReadOnlyList<string>> activeMods,
        Func<bool> trySpendAction,
        Action<string> log)
    {
        new KenshiLuaBindings(sandbox, modId, modFolder, bridge, activeMods, trySpendAction, log).Register();

        sandbox.Load("kenshilua_api", PreludeLua);
    }
}
