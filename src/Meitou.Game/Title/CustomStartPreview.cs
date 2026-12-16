using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Meitou: the custom start's live preview (<see cref="MeitouCustomStartPanel"/>): the selected character in its picked race, armour, weapons and
/// backpack, drawn as the character editor's stage (<see cref="CustomStartPreviewHost"/>) and turned by dragging. What the start rolls (a race left as
/// rolled, the face, gear left as rolled) is shown as one sample roll per character.
/// </summary>
internal sealed class CustomStartPreview
{
    /// <summary>
    /// The stage picture, turned by dragging.
    /// </summary>
    readonly StageView _view = new(KitMotion.Id(0x84A8u));

    /// <summary>
    /// Draws the preview of the character <paramref name="kit"/> dresses, rolled from <paramref name="seed"/>, in <paramref name="r"/>; nothing
    /// without game data or starts.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, UiRect r, float s, StartKit kit, int seed)
    {
        if (RecordOf(player, kit) is not { } recordId) return;

        _view.DrawBackdrop(canvas, r, s);
        var (width, height) = StageView.PixelSize(r);
        player.Frontend.RequestStartPreview?.Invoke(recordId, kit, seed, _view.Yaw, width, height);
        StageView.DrawPicture(canvas, player, r, s, CustomStartPreviewHost.TextureName);
    }

    /// <summary>
    /// The record the character is made of, as the start makes it (<see cref="CustomStart.Build"/>): the kit's animal, else the default start's
    /// character record; null without game data, starts or such a record.
    /// </summary>
    static string? RecordOf(PlayerInterface player, StartKit kit)
    {
        if (player.Frontend.GameData is not { } db || MeitouCustomStartPanel.BaseStart(player.Frontend.Starts) is not { } baseStart) return null;

        return CustomStart.IsAnimal(db, kit.Animal) ? kit.Animal : CustomStart.MemberRecord(db, baseStart);
    }
}
