using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Small equipment silhouettes drawn with the shared renderer, without shipping Kenshi artwork or relying on font glyph coverage.
/// </summary>
internal static class CraftEquipmentIcon
{
    /// <summary>
    /// Outlines of equipment categories, using a stable stroke size on Vulkan and Metal.
    /// </summary>
    static readonly IReadOnlyDictionary<string, Vector2[][]> Shapes = new Dictionary<string, Vector2[][]>
    {
        ["weapon"] = [[new(4, 17), new(15, 3), new(17, 2), new(16, 6), new(6, 16)], [new(3, 11), new(10, 17)]],
        ["crossbow"] = [[new(3, 5), new(7, 3), new(12, 5), new(16, 11), new(16, 15)], [new(3, 5), new(16, 15)],
            [new(4, 16), new(15, 4)], [new(3, 14), new(7, 18)]],
        ["head"] = [[new(3, 14), new(3, 10), new(5, 5), new(10, 3), new(15, 5), new(17, 10), new(17, 14), new(3, 14)],
            [new(10, 3), new(10, 10)], [new(5, 14), new(5, 17)], [new(15, 14), new(15, 17)]],
        ["body"] = [[new(5, 3), new(8, 5), new(12, 5), new(15, 3), new(17, 8), new(14, 10), new(14, 17),
            new(6, 17), new(6, 10), new(3, 8), new(5, 3)], [new(7, 10), new(13, 10)], [new(10, 6), new(10, 16)]],
        ["shirt"] = [[new(7, 3), new(8, 5), new(12, 5), new(13, 3), new(18, 7), new(15, 11), new(13, 9), new(13, 17),
            new(7, 17), new(7, 9), new(5, 11), new(2, 7), new(7, 3)]],
        ["legs"] = [[new(5, 3), new(15, 3), new(15, 17), new(11, 17), new(10, 9), new(9, 17), new(5, 17), new(5, 3)],
            [new(5, 6), new(15, 6)]],
        ["boots"] = [[new(4, 3), new(9, 3), new(9, 12), new(12, 14), new(12, 17), new(3, 17), new(4, 3)],
            [new(12, 3), new(16, 3), new(16, 10), new(18, 13), new(18, 16), new(14, 16)]],
        ["backpack"] = [[new(5, 5), new(15, 5), new(17, 8), new(17, 17), new(3, 17), new(3, 8), new(5, 5)],
            [new(7, 5), new(7, 2), new(13, 2), new(13, 5)], [new(6, 11), new(14, 11), new(14, 15), new(6, 15), new(6, 11)]],
        ["belt"] = [[new(2, 7), new(18, 7), new(18, 13), new(2, 13), new(2, 7)],
            [new(8, 6), new(13, 6), new(13, 14), new(8, 14), new(8, 6)], [new(10, 10), new(15, 10)]],
        ["arm"] = [[new(5, 3), new(9, 3), new(10, 10), new(15, 13), new(16, 17), new(12, 17), new(6, 12), new(5, 3)],
            [new(6, 10), new(10, 10)]],
        ["leg"] = [[new(7, 2), new(12, 2), new(11, 10), new(12, 14), new(17, 15), new(17, 18), new(6, 18),
            new(7, 11), new(7, 2)], [new(7, 10), new(11, 10)]],
    };

    /// <summary>
    /// The equipment shape appropriate to the record, or none for consumables, resources and unrecognised mod slots.
    /// </summary>
    internal static string? Kind(GameRecord? record) => record?.Type switch
    {
        FcsRecordType.Weapon => "weapon",
        FcsRecordType.Crossbow => "crossbow",
        FcsRecordType.Container => "backpack",
        FcsRecordType.LimbReplacement => record.GetInt("slot") switch { 50 or 51 => "arm", 52 or 53 => "leg", _ => null },
        FcsRecordType.Armour or FcsRecordType.Item => (AttachSlot)record.GetInt("slot", (int)AttachSlot.None) switch
        {
            AttachSlot.Hat => "head",
            AttachSlot.Body => "body",
            AttachSlot.Shirt => "shirt",
            AttachSlot.Legs => "legs",
            AttachSlot.Boots => "boots",
            AttachSlot.Backpack => "backpack",
            AttachSlot.Belt => "belt",
            _ => null,
        },
        _ => null,
    };

    /// <summary>
    /// Draws a recognised silhouette in a normalized 20 by 20 square; returns false when the recipe does not make equipment.
    /// </summary>
    public static bool Draw(KitCanvas canvas, PlayerInterface player, string? record, UiRect box, Vector4 colour)
    {
        var data = record is null ? null : player.ItemCells.ItemIcons?.Database.Find(record);
        if (Kind(data) is not { } kind) return false;

        float unit = MathF.Min(box.Width, box.Height) / 20f;
        var origin = new Vector2(box.X + (box.Width - 20f * unit) / 2, box.Y + (box.Height - 20f * unit) / 2);
        foreach (var path in Shapes[kind])
        {
            for (int i = 1; i < path.Length; i++)
                canvas.Renderer.Line(origin + path[i - 1] * unit, origin + path[i] * unit, MathF.Max(1f, 1.3f * unit), colour);
        }

        return true;
    }


}
