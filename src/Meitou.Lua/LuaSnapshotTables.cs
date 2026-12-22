using Meitou.Simulation.Scripting;
using MoonSharp.Interpreter;

namespace Meitou.Lua;

/// <summary>
/// Builds the plain Lua tables the KenshiLua prelude's metatables wrap from the immutable world snapshots; the key set (and its insertion order)
/// is the contract with the prelude and with <c>json.encode</c>.
/// </summary>
internal static class LuaSnapshotTables
{
    /// <summary>
    /// A character's table: identity, position, state flags, relations, and its <c>parts</c> list.
    /// </summary>
    internal static Table Character(Script s, LuaCharSnap c)
    {
        Table t = new(s);
        t["slot"] = c.Slot;
        t["gen"] = c.Gen;
        t["name"] = c.Name;

        t["faction"] = c.Faction;
        t["is_player"] = c.IsPlayer;

        t["x"] = c.X;
        t["y"] = c.Y;
        t["z"] = c.Z;

        t["hp"] = c.Hp;
        t["down"] = c.Down;
        t["dead"] = c.Dead;

        t["unconcious"] = c.Unconscious || c.Dead;

        t["in_combat"] = c.InCombat;
        t["squad_id"] = c.SquadId;
        t["squad_size"] = c.SquadSize;
        t["slave_state"] = (int)c.SlaveState;
        t["isChained"] = c.Chained;
        t["kidnapped"] = c.Kidnapped;
        t["free_to_go"] = c.FreeToGo;
        t["knockout_timer"] = c.KnockoutTimer;
        if (c.InWhat is { } fixture) t["in_what"] = fixture;

        t["toughness"] = c.Toughness;
        t["blood"] = c.Blood;
        t["max_blood"] = c.MaxBlood;

        t["relation"] = c.Relation;
        t["is_enemy"] = c.IsEnemy;
        t["is_ally"] = c.IsAlly;

        t["is_trader"] = c.IsTrader;
        t["bounty"] = c.Bounty;
        t["template_id"] = c.TemplateId;

        t["is_animal"] = c.IsAnimal;
        t["age"] = c.Age;
        t["race_id"] = c.RaceId;
        t["race_string_id"] = c.RaceStringId;
        t["is_female"] = c.IsFemale;
        t["is_human"] = c.IsHuman;

        t["parts"] = BodyParts(s, c);
        return t;
    }

    /// <summary>
    /// A character's stored stat values keyed by KenshiLua <c>CharStats</c> field name.
    /// </summary>
    internal static Table StatsTable(Script s, IReadOnlyDictionary<string, double> stats)
    {
        Table t = new(s);
        foreach (var (k, v) in stats) t[k] = v;
        return t;
    }

    /// <summary>
    /// A character's appearance <see cref="Meitou.Data.Fcs.FcsRecord"/> as plain <c>fdata</c>, <c>sdata</c>, <c>bdata</c>, <c>vecdata</c> and
    /// <c>lists</c> tables.
    /// </summary>
    internal static Table AppearanceTable(Script s, Meitou.Data.Fcs.FcsRecord rec)
    {
        Table app = new(s);

        Table fdata = new(s);
        foreach (var (k, v) in rec.Floats) fdata[k] = (double)v;
        app["fdata"] = fdata;

        Table sdata = new(s);
        foreach (var (k, v) in rec.Strings) sdata[k] = v;
        app["sdata"] = sdata;

        Table bdata = new(s);
        foreach (var (k, v) in rec.Bools) bdata[k] = v;
        app["bdata"] = bdata;

        Table vecdata = new(s);
        foreach (var (k, v) in rec.Vector3S)
        {
            Table vt = new(s);
            vt["x"] = (double)v.X;
            vt["y"] = (double)v.Y;
            vt["z"] = (double)v.Z;
            vecdata[k] = vt;
        }

        app["vecdata"] = vecdata;

        Table lists = new(s);
        foreach (var (listName, refs) in rec.References)
        {
            Table arr = new(s);
            for (int i = 0; i < refs.Count; i++) arr[i + 1] = refs[i].TargetStringId;
            lists[listName] = arr;
        }

        app["lists"] = lists;
        return app;
    }

    /// <summary>
    /// The 1-based body part list of a character; one fatal chest at its hit points when the snapshot lists none.
    /// </summary>
    private static Table BodyParts(Script s, LuaCharSnap c)
    {
        Table parts = new(s);

        if (c.Parts is not { Count: > 0 } pl)
        {
            parts[1] = DefaultChest(s, c);
            return parts;
        }

        for (int i = 0; i < pl.Count; i++)
        {
            parts[i + 1] = BodyPart(s, pl[i], i);
        }

        return parts;
    }

    /// <summary>
    /// One scanned body part.
    /// </summary>
    private static Table BodyPart(Script s, LuaBodyPartSnap p, int index)
    {
        Table pt = new(s);
        pt["part_index"] = index;
        pt["name"] = p.Name;
        pt["flesh"] = p.Flesh;
        pt["fleshStun"] = p.Stun;

        pt["max_hp"] = p.MaxHp;
        pt["stored_max_hp"] = p.StoredMaxHp > 0 ? p.StoredMaxHp : p.MaxHp;
        pt["fatal"] = p.Fatal;
        pt["robotic"] = p.Robotic;

        pt["wearDamage"] = p.Wear;
        pt["juryRigging"] = p.JuryRig;
        return pt;
    }

    /// <summary>
    /// The stand-in single chest part for a character whose snapshot lists no parts.
    /// </summary>
    private static Table DefaultChest(Script s, LuaCharSnap c)
    {
        Table pt = new(s);
        pt["name"] = "chest";
        pt["flesh"] = c.Hp;
        pt["fleshStun"] = 0;

        pt["max_hp"] = 100;
        pt["fatal"] = true;
        pt["wearDamage"] = 0;
        pt["juryRigging"] = 0;
        return pt;
    }

    /// <summary>
    /// A fixture's instance id, template and current operator handles.
    /// </summary>
    internal static Table Furniture(Script script, ScriptFurniture furniture, string name, int player)
    {
        Table result = new(script);
        result["id"] = furniture.Id;
        result["name"] = name;
        result["record"] = furniture.Record;
        result["owner"] = furniture.Owner;
        result["is_player"] = player >= 0 && furniture.Owner == player;
        result["x"] = furniture.Position.X;
        result["y"] = furniture.Position.Y;
        result["z"] = furniture.Position.Z;

        Table operators = new(script);
        foreach (var id in furniture.Operators)
        {
            Table handle = new(script);
            handle["slot"] = id.Slot;
            handle["gen"] = id.Generation;
            operators.Append(DynValue.NewTable(handle));
        }

        result["operators"] = operators;
        return result;
    }

    /// <summary>
    /// A door or gate's table.
    /// </summary>
    internal static Table Door(Script s, LuaDoorSnap d)
    {
        Table t = new(s);
        t["id"] = d.Id;
        t["building"] = d.Building;
        t["name"] = d.Building;

        t["owner"] = d.Owner;
        t["is_player"] = d.IsPlayer;

        t["x"] = d.X;
        t["y"] = d.Y;
        t["z"] = d.Z;

        t["open_amount"] = d.OpenAmount;
        t["motion"] = d.Motion;

        t["locked"] = d.Locked;
        t["broken"] = d.Broken;
        t["is_gate"] = d.IsGate;
        return t;
    }

    /// <summary>
    /// An inventory item's table.
    /// </summary>
    internal static Table Item(Script s, LuaItemSnap it)
    {
        Table t = new(s);
        t["record"] = it.Record;
        t["name"] = it.Name;
        t["type"] = it.Type;

        t["section"] = it.Section;
        t["qty"] = it.Qty;
        t["level"] = it.Level;
        return t;
    }

    /// <summary>
    /// The camera's table: eye position, forward vector, yaw, pitch and field of view.
    /// </summary>
    internal static Table Camera(Script s, LuaCameraSnap c)
    {
        Table t = new(s);
        t["x"] = c.X;
        t["y"] = c.Y;
        t["z"] = c.Z;

        t["fx"] = c.FwdX;
        t["fy"] = c.FwdY;
        t["fz"] = c.FwdZ;

        t["yaw"] = c.Yaw;
        t["pitch"] = c.Pitch;
        t["fov"] = c.FovY;
        return t;
    }

    /// <summary>
    /// A game-data lookup result's table.
    /// </summary>
    internal static Table GameData(Script s, LuaGameDataRecord rec)
    {
        Table t = new(s);
        t["id"] = rec.Id;
        t["stringID"] = rec.Id;
        t["name"] = rec.Name;
        t["type"] = rec.Type;
        return t;
    }
}
