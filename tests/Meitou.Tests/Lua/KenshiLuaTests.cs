using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Ui;
using Meitou.Lua;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;

namespace Meitou.Tests.Lua;

/// <summary>
/// Unit tests for the built-in <c>Meitou.Lua</c> KenshiLua compatibility host, sandbox budgets,
/// scoped require/io, MyGUI shim, and world action queuing.
/// </summary>
public sealed class KenshiLuaTests
{
    /// <summary>
    /// The sample mod's <c>scripts/init/main.lua</c>: exercises require, io, json, the MyGUI shim, the handlers and the world API.
    /// </summary>
    const string SampleMainLua = """
        local h = require('helper')
        local okEsc = pcall(function() require('../../escape') end)
        local f = io.open('config.txt', 'r')
        local cfg = f and f:read('*a') or ''
        if f then f:close() end
        local j = json.decode(json.encode({ tag = h.ok, esc = okEsc }))
        local img = MyGUI.createImageBox('ImageBox', 10, 20, 64, 32, 'klImg', 'Back')
        img:setImageInfo('atlas.png', 0, 0, 128, 64, 32, 32)
        img:setImageIndex(2)
        img:setColour(MyGUI.Colour.new(1, 0.5, 0, 1))
        local btn = MyGUI.createButton('Button', 10, 60, 120, 32, MyGUI.Align.Left, 'Back', 'klBtn')
        btn:setCaption('OPEN')
        btn:registerCallback('MouseButtonClick', function()
          local blds = getGameWorld():getBuildings()
          if #blds > 0 then blds[1]:closeDoor() end
        end)
        local runs = 0
        registerHandler('onPlayerLoadFromSerialise', function(_, gd)
          runs = gd:getNumber('runs', 0) + 1
          KenshiLua.log('LOAD:' .. runs .. ':' .. j.tag .. ':' .. tostring(j.esc) .. ':' .. cfg:gsub('%s+', ''))
        end)
        registerHandler('onPlayerSerialise', function(_, gd) gd:setNumber('runs', runs) end)
        registerHandler('onBuildingLoaded', function(b)
          KenshiLua.log('BLD:' .. b:getDoor():getId() .. ':' .. tostring(b:getFaction():isThePlayer()))
        end)
        registerHandler('onCharacterSelect', function(c)
          local rec = getGameWorld().gamedata:getDataByName('Can of Milk', itemType.ITEM)
          c:giveItem(rec, 2)
          c.medical:amputate(RobotLimbs.LEFT_ARM)
          c.medical.blood = 42
          c.medical.fed = 1.5
          KenshiLua.log('SEL:' .. c:getName() .. ':' .. rec.id)
        end)
        registerHandler('onKeyDown', function(k) KenshiLua.log('KEY:' .. k) end)
        Events.on('MyGUI::Gui::eventFrameStart', function(_)
          local count = 0
          for c in pairs(getGameWorld():getCharacterUpdateList()) do
            if c:getName() then count = count + 1 end
          end
          KenshiLua.log('FRAME:' .. count)
        end)
        """;

    /// <summary>
    /// A world bridge with fixed answers that records the actions the mods queue.
    /// </summary>
    sealed class FakeWorldBridge : ILuaWorldBridge
    {
        /// <summary>
        /// The game hours the bridge reports.
        /// </summary>
        public double? GameHours { get; set; } = 48.5;

        /// <summary>
        /// The player's cats the bridge reports.
        /// </summary>
        public long? PlayerCats { get; set; } = 2500;

        /// <summary>
        /// The selected character's name the bridge reports.
        /// </summary>
        public string? SelectedName { get; set; } = "Beep";

        /// <summary>
        /// The view size the bridge reports.
        /// </summary>
        public (int Width, int Height) ViewSize { get; set; } = (1920, 1080);

        /// <summary>
        /// The world snapshot the bridge reports.
        /// </summary>
        public LuaWorldSnapshot Scan { get; set; } = LuaWorldSnapshot.Empty;

        /// <summary>
        /// The camera the bridge reports.
        /// </summary>
        public LuaCameraSnap? Camera { get; set; } = new(0, 80, -140, 0, -0.422, 0.906, 0, -25, 45, 16.0 / 9.0);

        /// <summary>
        /// The actions the mods queued, in order.
        /// </summary>
        public List<LuaWorldAction> Actions { get; } = [];

        /// <summary>
        /// A record named <paramref name="name"/> of the given kind (5 when none); null for a blank name.
        /// </summary>
        public LuaGameDataRecord? LookupGameData(string name, int? kind) =>
            string.IsNullOrWhiteSpace(name) ? null : new LuaGameDataRecord("rec:" + name, name, kind ?? 5);

        public LuaGameDataRecord? LookupGameDataById(string stringId, int? kind) =>
            string.IsNullOrWhiteSpace(stringId) ? null : new LuaGameDataRecord(stringId, stringId, kind ?? 5);

        /// <summary>
        /// Records <paramref name="action"/>.
        /// </summary>
        public void EnqueueAction(LuaWorldAction action) => Actions.Add(action);

        /// <summary>
        /// Optional lazy per-character stats returned by <see cref="GetCharacterStats"/>.
        /// </summary>
        public Dictionary<(int Slot, int Gen), IReadOnlyDictionary<string, double>> CharStats { get; } = [];

        /// <summary>
        /// Optional lazy per-character appearance records returned by <see cref="GetCharacterAppearance"/>.
        /// </summary>
        public Dictionary<(int Slot, int Gen), FcsRecord> CharAppearances { get; } = [];

        /// <inheritdoc />
        public IReadOnlyDictionary<string, double>? GetCharacterStats(int slot, int generation) =>
            CharStats.TryGetValue((slot, generation), out var s) ? s : null;

        /// <inheritdoc />
        public FcsRecord? GetCharacterAppearance(int slot, int generation) =>
            CharAppearances.TryGetValue((slot, generation), out var a) ? a : null;
    }

    /// <summary>
    /// An endless loop faults the sandbox on its budget; a path outside the mod folder is rejected.
    /// </summary>
    [Fact]
    public void Sandbox_EnforcesBudget_And_SafePathRejectsTraversal()
    {
        List<string> logs = [];
        LuaSandbox box = new("budget-test", new LuaLimits { InstructionsPerCall = 2000 }, 42, _ => { }, logs.Add);
        box.Load("loop", "while true do end");

        Assert.True(box.Faulted);
        Assert.Equal("budget", box.FaultReason);
        Assert.Null(LuaSandbox.SafePath("C:/mods/demo", "../secret.txt"));
        Assert.Null(LuaSandbox.SafePath("C:/mods/demo", "C:/Windows/win.ini"));
    }

    /// <summary>
    /// A mod without Lua scripts starts nothing.
    /// </summary>
    [Fact]
    public void Host_StaysIdle_WhenNoEnabledModsHaveLuaScripts()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "meitou_lua_idle_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(tmp, "PlainMod"));
        try
        {
            FakeWorldBridge bridge = new();
            KenshiLuaHost host = new(bridge, new LuaHudState());
            Assert.Equal(0, host.DiscoverEnabledMods([("PlainMod", Path.Combine(tmp, "PlainMod"))]));
            Assert.False(host.HasRunningMods);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    /// <summary>
    /// The sample mod's handlers, HUD widgets, saved state and queued world actions work through a start, a stop and a restart.
    /// </summary>
    [Fact]
    public void Host_RunsKenshiLuaParitySurface_EndToEnd()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "meitou_lua_e2e_" + Guid.NewGuid().ToString("N")[..8]);
        string modDir = WriteSampleMod(tmp);

        try
        {
            FakeWorldBridge bridge = new() { Scan = SampleScan() };
            LuaHudState hud = new();
            List<string> logs = [];
            KenshiLuaHost host = new(bridge, hud, log: logs.Add, stateDir: Path.Combine(tmp, "state"));

            Assert.Equal(1, host.DiscoverEnabledMods([("SampleKL", modDir)]));
            Assert.Contains("SampleKL", host.StartAll());
            Assert.True(host.HasRunningMods);

            host.Tick([new LuaGameEvent("hit", new Dictionary<string, object?> { ["damage"] = 25.0 })]);
            host.NotifyKeyDown(0x4E);
            host.DispatchHudClick("kl:SampleKL", "klBtn");

            AssertSampleLogs(logs);
            AssertSampleHud(hud);
            AssertSampleActions(bridge);

            host.Stop("SampleKL");
            Assert.False(hud.HasAny);

            Assert.True(host.Start("SampleKL").Ok);
            Assert.Contains(logs, l => l.Contains("LOAD:2:"));
            host.StopAll();
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    /// <summary>
    /// The overlay opens when a widget exists, binds its slots, hands a click to its owner and closes when the widgets are gone.
    /// </summary>
    [Fact]
    public void LuaHudOverlay_OpensBindsAndDispatchesClicks_OnMyGuiScreenHost()
    {
        LuaHudState hud = new();
        (string Owner, string Id)? clicked = null;
        LuaHudOverlay overlay = new(hud, (owner, id) => clicked = (owner, id));
        MyGuiScreenHost screens = new(new());

        overlay.SyncOpen(screens);
        Assert.False(screens.IsOpen(LuaHudOverlay.ScreenId));

        Assert.True(hud.SetImage("kl:Demo", "spr0", 0.1, 0.2, 0.05, 0.05, "file:atlas.png", "0 0 32 32", "#FFFFFF", 0.9));
        Assert.True(hud.SetText("kl:Demo", "lbl0", 0.1, 0.1, 0.2, 0.04, "Hungry Bandit", "#FF5544"));
        Assert.True(hud.SetButton("kl:Demo", "btn0", 0.4, 0.4, 0.1, 0.05, "OK", "#FFFFFF"));

        overlay.SyncOpen(screens);
        Assert.True(screens.IsOpen(LuaHudOverlay.ScreenId));

        UiBindings bindings = new();
        overlay.Bind(bindings, 1920f, 1080f);
        Assert.Equal("Hungry Bandit", bindings.Text["luaTxt0"]);
        Assert.Equal("0 0 32 32", bindings.Properties["luaImg0"]["ImageRect"]);
        Assert.Equal("OK", bindings.Text["luaBtn0"]);

        overlay.HandleEvent(new MyGuiEvent(LuaHudOverlay.ScreenId, "luaBtn0", "click", ""));
        Assert.Equal(("kl:Demo", "btn0"), clicked);

        hud.ClearMod("kl:Demo");
        overlay.SyncOpen(screens);
        Assert.False(screens.IsOpen(LuaHudOverlay.ScreenId));
    }

    /// <summary>
    /// The overlay is registered as a HUD panel, so Escape does not close it or swallow the key before the game menu opens.
    /// </summary>
    [Fact]
    public void LuaHudOverlay_IsRegisteredAsPanel_AndIgnoresEscape()
    {
        LuaHudState hud = new();
        LuaHudOverlay overlay = new(hud, (_, _) => { });
        MyGuiScreenHost screens = new(new());

        Assert.True(hud.SetText("kl:Demo", "lbl0", 0.1, 0.1, 0.2, 0.04, "HUD", "#FFFFFF"));
        overlay.SyncOpen(screens);
        Assert.True(screens.IsOpen(LuaHudOverlay.ScreenId));

        Assert.False(screens.Escape());
        Assert.True(screens.IsOpen(LuaHudOverlay.ScreenId));
    }

    /// <summary>
    /// <c>Meitou.spawn</c>, <c>waitFrames</c>, <c>waitUntil</c>, <c>after</c>, and <c>cancel</c> advance cooperatively across frames.
    /// </summary>
    [Fact]
    public void Coroutines_SupportWaitFramesWaitUntilAfterAndCancel()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "meitou_lua_co_" + Guid.NewGuid().ToString("N")[..8]);
        string modDir = Path.Combine(tmp, "CoMod");
        Directory.CreateDirectory(Path.Combine(modDir, "scripts", "init"));
        File.WriteAllText(Path.Combine(modDir, "scripts", "init", "main.lua"), """
            local gate = false
            local cancelledId = Meitou.spawn(function()
              Meitou.waitFrames(2)
              KenshiLua.log('SHOULD_NOT_RUN')
            end)
            Meitou.cancel(cancelledId)

            Meitou.spawn(function()
              KenshiLua.log('STEP:1')
              Meitou.waitFrames(2)
              KenshiLua.log('STEP:2')
              gate = true
              Meitou.waitUntil(function() return gate end)
              KenshiLua.log('STEP:3')
            end)

            Meitou.after(0, function()
              KenshiLua.log('AFTER:OK')
            end)
            """);

        try
        {
            List<string> logs = [];
            using KenshiLuaHost host = new(new FakeWorldBridge(), new LuaHudState(), log: logs.Add);
            Assert.Equal(1, host.DiscoverEnabledMods([("CoMod", modDir)]));
            Assert.Contains("CoMod", host.StartAll());

            for (int i = 0; i < 6; i++) host.Tick();

            Assert.Contains(logs, l => l.Contains("STEP:1"));
            Assert.Contains(logs, l => l.Contains("STEP:2"));
            Assert.Contains(logs, l => l.Contains("STEP:3"));
            Assert.Contains(logs, l => l.Contains("AFTER:OK"));
            Assert.DoesNotContain(logs, l => l.Contains("SHOULD_NOT_RUN"));
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    /// <summary>
    /// A reload re-runs modified scripts on disk and preserves persisted GameData across it.
    /// </summary>
    [Fact]
    public void HotReload_ReloadsModifiedScript_AndPreservesGameData()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "meitou_lua_hr_" + Guid.NewGuid().ToString("N")[..8]);
        string modDir = Path.Combine(tmp, "HrMod");
        string mainPath = Path.Combine(modDir, "scripts", "init", "main.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(mainPath)!);
        File.WriteAllText(mainPath, """
            local n = 0
            registerHandler('onPlayerLoadFromSerialise', function(_, gd)
              n = gd:getNumber('count', 0) + 1
              KenshiLua.log('VER:1:' .. n)
            end)
            registerHandler('onPlayerSerialise', function(_, gd) gd:setNumber('count', n) end)
            """);

        try
        {
            List<string> logs = [];
            using KenshiLuaHost host = new(new FakeWorldBridge(), new LuaHudState(), log: logs.Add, stateDir: Path.Combine(tmp, "state"));
            Assert.Equal(1, host.DiscoverEnabledMods([("HrMod", modDir)]));
            Assert.Contains("HrMod", host.StartAll());
            Assert.Contains(logs, l => l.Contains("VER:1:1"));

            File.WriteAllText(mainPath, """
                -- modified for hot-reload
                local n = 0
                registerHandler('onPlayerLoadFromSerialise', function(_, gd)
                  n = gd:getNumber('count', 0) + 1
                  KenshiLua.log('VER:2:' .. n)
                end)
                registerHandler('onPlayerSerialise', function(_, gd) gd:setNumber('count', n) end)
                """);

            // Reloaded by hand: the file watcher's delivery is a matter of timing.
            Assert.True(host.Reload("HrMod").Ok);
            Assert.Contains(logs, l => l.Contains("VER:2:2"));
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    /// <summary>
    /// <see cref="LuaMods.CaptureCamera"/> converts the active <see cref="WorldCamera"/> into a <see cref="LuaCameraSnap"/>
    /// that projects world targets onto screen coordinates through <see cref="SimulationLuaBridge.SetCamera"/>.
    /// </summary>
    [Fact]
    public void CaptureCamera_And_BuildCombatHitEvent_FeedLuaProjectionAndOnCombatHit()
    {
        WorldCamera cam = new()
        {
            Target = new Vector3(0, 0, 0),
            Yaw = 0f,
            Pitch = 0f,
            Distance = 100f,
            FieldOfView = 50f * MathF.PI / 180f,
        };
        LuaCameraSnap snap = LuaMods.CaptureCamera(cam, 1920, 1080);
        Assert.InRange(snap.FovY, 49.9, 50.1);
        Assert.InRange(snap.Aspect, 1.77, 1.78);
        Assert.True(snap.FwdZ < -0.99);

        CombatHit hit = new(
            Tick: 120,
            Source: CombatHitSource.Melee,
            Attacker: new CharacterId(1, 1),
            Victim: new CharacterId(2, 1),
            Sequence: 3,
            Blow: 1,
            Part: 1,
            Damage: new HitDamage(Cut: 18.5f, Blunt: 6.5f, Pierce: 0f, ExtraStun: 2f),
            Absorbed: default,
            VictimPosition: new Vector3(0, 0, 0),
            Travel: new Vector3(1, 0, 0),
            VictimYaw: 0f,
            CutDirection: 0,
            LowStrike: false,
            Intended: true,
            VictimWasAlive: true,
            VictimWasIncapacitated: false);
        LuaGameEvent ev = LuaMods.BuildCombatHitEvent(null, hit);
        Assert.Equal("hit", ev.Name);
        Assert.Equal("melee", ev.Payload["source"]);
        Assert.Equal(25.0, Convert.ToDouble(ev.Payload["damage"]));

        string tmp = Path.Combine(Path.GetTempPath(), "meitou_lua_cam_" + Guid.NewGuid().ToString("N")[..8]);
        string modDir = Path.Combine(tmp, "CamHitMod");
        Directory.CreateDirectory(Path.Combine(modDir, "scripts", "init"));
        File.WriteAllText(Path.Combine(modDir, "scripts", "init", "main.lua"), """
            registerHandler('onCombatHit', function(e)
              local p = getGameWorld():getCamera():project(e.x, e.y, e.z)
              KenshiLua.log('HIT:' .. e.source .. ':' .. math.floor(e.damage) .. ':' .. math.floor(p.x * 100) .. ':' .. math.floor(p.y * 100) .. ':' .. tostring(p.visible))
            end)
            """);
        try
        {
            SimulationLuaBridge bridge = new();
            bridge.SetViewSize(1920, 1080);
            bridge.SetCamera(snap);

            List<string> logs = [];
            KenshiLuaHost host = new(bridge, new LuaHudState(), log: logs.Add);
            Assert.Equal(1, host.DiscoverEnabledMods([("CamHitMod", modDir)]));
            Assert.Contains("CamHitMod", host.StartAll());

            host.Tick([ev]);
            Assert.Contains(logs, l => l.Contains("HIT:melee:25:50:50:true"));
            host.StopAll();
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }

    /// <summary>
    /// Writes the sample mod (its main script, a helper, a config file and an atlas) under <paramref name="tmp"/>; its folder.
    /// </summary>
    static string WriteSampleMod(string tmp)
    {
        string modDir = Path.Combine(tmp, "SampleKL");
        Directory.CreateDirectory(Path.Combine(modDir, "scripts", "init"));
        Directory.CreateDirectory(Path.Combine(modDir, "gui", "gfx"));
        File.WriteAllBytes(Path.Combine(modDir, "gui", "gfx", "atlas.png"), [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(Path.Combine(modDir, "scripts", "helper.lua"), "return { ok = 'HELPER_OK' }");
        File.WriteAllText(Path.Combine(modDir, "config.txt"), "hello=world\n");
        File.WriteAllText(Path.Combine(modDir, "scripts", "init", "main.lua"), SampleMainLua);

        return modDir;
    }

    /// <summary>
    /// The world the sample mod reads: one selectable player character and one gate.
    /// </summary>
    static LuaWorldSnapshot SampleScan()
    {
        LuaBodyPartSnap[] parts = [new LuaBodyPartSnap("chest", 100, 0, 100, true)];
        LuaCharSnap character = new(1, 1, "Beep", 1, true, 0, 0, 10, 100, false, false, false, 1, parts, IsAlly: true, Relation: 100);
        LuaDoorSnap gate = new("d1", "gate_01", 1, true, 0, 0, 0, 1.0, "open", false, false, true);

        return new LuaWorldSnapshot([character], [gate], []);
    }

    /// <summary>
    /// The sample mod logged each handler's result.
    /// </summary>
    static void AssertSampleLogs(List<string> logs)
    {
        Assert.Contains(logs, l => l.Contains("LOAD:1:HELPER_OK:false:hello=world"));
        Assert.Contains(logs, l => l.Contains("BLD:gate_01:true"));
        Assert.Contains(logs, l => l.Contains("SEL:Beep:rec:Can of Milk"));
        Assert.Contains(logs, l => l.Contains("KEY:78"));
        Assert.Contains(logs, l => l.Contains("FRAME:1"));
    }

    /// <summary>
    /// The sample mod's image widget shows the atlas cell its script set.
    /// </summary>
    static void AssertSampleHud(LuaHudState hud)
    {
        Assert.Contains(hud.ImageSnapshot(), im => im.Texture.Contains("atlas.png") && im.Rect == "64 0 32 32");
    }

    /// <summary>
    /// The sample mod queued its door, item and medical actions.
    /// </summary>
    static void AssertSampleActions(FakeWorldBridge bridge)
    {
        Assert.Contains(bridge.Actions, a => a.Kind == "door.set_open" && a.TargetId == "gate_01" && !a.Flag);
        Assert.Contains(bridge.Actions, a => a.Kind == "item.give" && a.TargetId == "rec:Can of Milk" && a.Amount == 2);
        Assert.Contains(bridge.Actions, a => a.Kind == "medical.amputate" && a.Amount == 0);
        Assert.Contains(bridge.Actions, a => a.Kind == "medical.set_blood" && Math.Abs(a.X - 42) < 0.01);
        Assert.Contains(bridge.Actions, a => a.Kind == "medical.add_fed" && Math.Abs(a.X - 1.5) < 0.01);
    }

    /// <summary>
    /// Bare <c>local x</c> declarations inside generic <c>for ... in</c> loops start as <c>nil</c> (working around
    /// moonsharp-devs/moonsharp#263) without altering strings, comments, or line numbers.
    /// </summary>
    [Fact]
    public void BareLocalInGenericForLoop_StartsAsNil_AndPreservesStringsAndComments()
    {
        LuaSandbox sb = new("LocalNil", new LuaLimits(), 1, _ => { }, _ => { });
        const string code = """
            local function check()
              local keys = { "a", "b", "c" }
              local out = {}
              for _, key in ipairs(keys) do
                local clash
                local x, y
                if clash ~= nil or x ~= nil or y ~= nil then return "LEAKED:" .. type(clash) end
                if key == "b" then clash = "hit" end
                out[#out + 1] = key
              end
              local str = "local untouched"
              local longStr = [[local also_untouched]]
              -- local comment_untouched
              local function helper() return #out end
              return str .. ":" .. longStr .. ":" .. tostring(helper())
            end
            return check()
            """;
        var res = sb.Load("local_nil_test", code);
        Assert.False(sb.Faulted, sb.LastError);
        Assert.Equal("local untouched:local also_untouched:3", res.String);
    }

    /// <summary>
    /// Appearance tables, race lookup/swap, stat/limb scaling (including separate <c>limb._maxHealth</c> and <c>limb.flesh</c> writes),
    /// gender/human predicates, and C++ event aliases (with OIS scancode mapping) work end to end.
    /// </summary>
    [Fact]
    public void GrowthApis_SupportAppearanceStatsLimbsRaceSwapAndEvents()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "meitou-lua-growth-" + Guid.NewGuid().ToString("N")[..8]);
        string modDir = Path.Combine(tmp, "GrowthKL");
        Directory.CreateDirectory(Path.Combine(modDir, "scripts", "init"));

        const string lua = """
            local seen = {}
            Events.on('Character::_NV_select', function(c)
              seen.sel = c:getName() .. ':' .. tostring(c:isFemale()) .. ':' .. tostring(c:isHuman()) .. ':' .. c.myRace.data.stringID
              local app = c:getAppearance()
              local ad = c:getAppearanceData()
              ad.fdata.Height = 95.5
              ad.sdata.GrowthRaceKey = 'greenlander_child'
              ad.bdata.GrowthMature = true
              local target = getGameWorld().gamedata:getData('17-gamedata.quack', itemType.RACE)
              c:setRace(target)
              app.updatedAppearanceData = true
              seen.toughFn = type(c.stats.toughness)
              c.stats._strength = c.stats._strength * 1.1
              for _, limb in pairs(c.medical.anatomy) do
                if not limb:isRobotic() then
                  limb._maxHealth = limb._maxHealth * 1.25
                  limb.flesh = limb._maxHealth
                end
              end
              KenshiLua.log('GROW:' .. seen.sel .. ':' .. seen.toughFn .. ':' .. c.myRace.data.stringID)
            end)
            Events.on('Character::_NV_unselect', function(c)
              KenshiLua.log('UNSEL:' .. (c and c:getName() or 'nil'))
            end)
            Events.on('InputHandler::keyDownEvent', function(_, code)
              KenshiLua.log('CPPKEY:' .. tostring(code))
            end)
            """;

        File.WriteAllText(Path.Combine(modDir, "scripts", "init", "growth.lua"), lua);
        try
        {
            FcsRecord appRec = new();
            appRec.Floats["Height"] = 80f;
            appRec.Strings["head"] = "child_head_1";
            appRec.References["race"] = [new FcsReference("1535099-ChildrenOfKenshi.mod", 0, 0, 0)];

            LuaBodyPartSnap[] parts =
            [
                new LuaBodyPartSnap("chest", 80, 0, 120, true, Robotic: false, StoredMaxHp: 80),
                new LuaBodyPartSnap("left arm", 85, 0, 85, false, Robotic: true, StoredMaxHp: 85),
            ];
            LuaCharSnap child = new(
                1, 1, "Aiko", 1, true, 0, 0, 0, 80, false, false, false, 1, parts,
                RaceId: "Greenlander Child", RaceStringId: "1535099-ChildrenOfKenshi.mod",
                IsFemale: true, IsHuman: true);

            FakeWorldBridge bridge = new()
            {
                SelectedName = "Aiko",
                Scan = new LuaWorldSnapshot([child], [], []),
            };
            bridge.CharStats[(1, 1)] = new Dictionary<string, double> { ["_strength"] = 10, ["_toughness"] = 15 };
            bridge.CharAppearances[(1, 1)] = appRec;

            List<string> logs = [];
            using KenshiLuaHost host = new(bridge, log: logs.Add);
            Assert.Equal(1, host.DiscoverEnabledMods([("GrowthKL", modDir)]));
            Assert.Contains("GrowthKL", host.StartAll());

            host.Tick();
            bridge.SelectedName = null;
            host.Tick();
            host.NotifyKeyDown(0x1B); // VK_ESCAPE -> OIS KC_ESCAPE (1)

            Assert.Contains(logs, l => l.Contains("GROW:Aiko:true:true:1535099-ChildrenOfKenshi.mod:function:17-gamedata.quack"));
            Assert.Contains(logs, l => l.Contains("UNSEL:Aiko"));
            Assert.Contains(logs, l => l.Contains("CPPKEY:1"));

            Assert.Contains(bridge.Actions, a => a.Kind == "char.set_race" && a.TargetId == "17-gamedata.quack");
            LuaWorldAction appAct = Assert.Single(bridge.Actions, a => a.Kind == "appearance.apply");
            Assert.NotNull(appAct.Appearance);
            Assert.Equal(95.5f, appAct.Appearance!.Floats["Height"], 0.01f);
            Assert.Equal("greenlander_child", appAct.Appearance.Strings["GrowthRaceKey"]);
            Assert.True(appAct.Appearance.Bools["GrowthMature"]);
            // setRace updated the cached appearance race reference even without manual clearList/addToList
            Assert.Equal("17-gamedata.quack", appAct.Appearance.References["race"][0].TargetStringId);

            Assert.Contains(bridge.Actions, a => a.Kind == "stat.set" && Math.Abs(a.X - 11.0) < 0.01);
            // Only the organic chest (part 0) was updated: _maxHealth used pre-filter StoredMaxHp (80 * 1.25 = 100) and flesh was queued separately.
            Assert.Contains(bridge.Actions, a => a.Kind == "medical.set_part" && a.Amount == 0 && Math.Abs(a.X - 100.0) < 0.01 && double.IsNaN(a.Y));
            Assert.Contains(bridge.Actions, a => a.Kind == "medical.set_part" && a.Amount == 0 && double.IsNaN(a.X) && Math.Abs(a.Y - 100.0) < 0.01);
            Assert.DoesNotContain(bridge.Actions, a => a.Kind == "medical.set_part" && a.Amount == 1);
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        }
    }

    /// <summary>
    /// End-to-end test on a real <see cref="World"/>: <see cref="LuaActionApplier"/> and <see cref="Meitou.Simulation.Scripting.ScriptCommandRules"/>
    /// apply stat writes, independent organic part max-HP and flesh writes (skipping stumps), and <see cref="MedicalState.SetRaceParts"/>
    /// (preserving blood/hunger/stumps/prosthetic wear and invalidating cached summaries).
    /// </summary>
    [Fact]
    public void ScriptCommands_ApplyOnRealWorld_AndPreserveVitalsAndStumps()
    {
        var chest = new Meitou.Data.Gameplay.Bodies.BodyPartTemplate
        {
            StringId = "chest", Name = "Chest",
            Type = Meitou.Data.Gameplay.Bodies.BodyPartType.Torso, Vital = true,
        };
        var leftArm = new Meitou.Data.Gameplay.Bodies.BodyPartTemplate
        {
            StringId = "left arm", Name = "Left Arm",
            Type = Meitou.Data.Gameplay.Bodies.BodyPartType.Arm, CollapsePart = 4, Severance = true,
        };
        var childRace = new Meitou.Data.Gameplay.Bodies.RaceData
        {
            StringId = "child_race", Name = "Child",
            Anatomy = [new(chest, 100, 80f), new(leftArm, 50, 80f)],
        };
        var adultRace = new Meitou.Data.Gameplay.Bodies.RaceData
        {
            StringId = "adult_race", Name = "Adult",
            Anatomy = [new(chest, 100, 100f), new(leftArm, 50, 100f)],
        };

        var db = Meitou.Tests.Simulation.SyntheticTown.Database(anatomy: true);
        using var world = Meitou.Tests.Simulation.SyntheticTown.World(3, 1, db: db, bodies: true, extra: [new Meitou.Simulation.Player.PlayerSystem()]);
        world.RunTicks(1);
        int slot = Enumerable.Range(0, world.Characters.HighWater).First(s => world.Characters.Cold(s) is not null);
        var id = world.Characters.IdOf(slot);
        var cold = world.Characters.Cold(slot)!;
        cold.Name = "Aiko";
        cold.IsPlayer = true;
        cold.Race = childRace;
        cold.Stats = new CharacterStats();
        cold.Stats[Meitou.Data.Gameplay.Bodies.StatsEnumerated.Strength] = 10f;
        var med = MedicalState.Create(childRace, 10f);
        med.Blood = 63.5f;
        med.Hunger = 1.75f;
        med.Fed = 12.5f;
        med.LimbPart(0)!.Limb = LimbState.Stump;
        med.LimbPart(0)!.Flesh = -10f;
        cold.Medical = med;

        var bridge = new SimulationLuaBridge(db);
        bridge.Observe(world);

        // Apply stat.set, organic maxHp, organic flesh, and a stump write (which must be ignored) through LuaActionApplier + World.RunTicks
        bridge.EnqueueAction(new LuaWorldAction("stat.set", TargetSlot: id.Slot, TargetGen: id.Generation, Amount: (int)Meitou.Data.Gameplay.Bodies.StatsEnumerated.Strength, X: 25.0));
        bridge.EnqueueAction(new LuaWorldAction("medical.set_part", TargetSlot: id.Slot, TargetGen: id.Generation, Amount: 0, X: 96.0, Y: double.NaN));
        bridge.EnqueueAction(new LuaWorldAction("medical.set_part", TargetSlot: id.Slot, TargetGen: id.Generation, Amount: 0, X: double.NaN, Y: 90.0));
        bridge.EnqueueAction(new LuaWorldAction("medical.set_part", TargetSlot: id.Slot, TargetGen: id.Generation, Amount: 1, X: 120.0, Y: 120.0));
        bridge.ApplyQueuedActions(world);
        world.RunTicks(1);

        Assert.Equal(25f, cold.Stats[Meitou.Data.Gameplay.Bodies.StatsEnumerated.Strength], 0.01f);
        Assert.Equal(96f, med.Parts[0].MaxHp, 0.01f);
        Assert.Equal(90f, med.Parts[0].Flesh, 0.01f);
        // Stump was skipped (not set to 120; still negative after the tick)
        Assert.Equal(5f, med.Parts[1].MaxHp, 0.01f);
        Assert.True(med.Parts[1].Flesh < 0f);

        // Save/load preserves ScriptBaseHp and prunes stale keys
        var floats = new Dictionary<string, float> { ["meitou basehp9"] = 50f };
        var bools = new Dictionary<string, bool>();
        var strings = new Dictionary<string, string>();
        var ints = new Dictionary<string, int>();
        med.WriteSave(floats, bools, strings, ints);
        Assert.Equal(96f, floats["meitou basehp0"], 0.01f);
        Assert.False(floats.ContainsKey("meitou basehp9"));
        Assert.False(floats.ContainsKey("meitou basehp1"));

        var loaded = MedicalState.ReadSave(childRace, floats, bools, strings, idStr => idStr == "chest" ? chest : leftArm, ints);
        Assert.Equal(96f, loaded.Parts[0].MaxHp, 0.01f);

        // Prime cached summary, then SetRaceParts must invalidate it and keep stump flesh <= 5
        _ = med.WorstPart;
        med.SetRaceParts(adultRace);
        Assert.Equal(63.5f, med.Blood, 0.01f);
        Assert.Equal(1.75f, med.Hunger, 0.01f);
        Assert.Equal(12.5f, med.Fed, 0.01f);
        Assert.Equal(100f, med.Parts[0].MaxHp, 0.01f);
        Assert.Equal(LimbState.Stump, med.LimbPart(0)!.Limb);
        Assert.True(med.LimbPart(0)!.Flesh <= 5f);
        Assert.Equal(100f, med.Parts[0].Flesh, 0.01f);
        Assert.True(med.WorstPart <= 1f);
    }
}
