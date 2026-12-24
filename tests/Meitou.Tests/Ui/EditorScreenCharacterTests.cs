using System.Numerics;
using Meitou.Game;
using Meitou.Game.Editor;
using Meitou.Simulation;

namespace Meitou.Tests.Ui;

/// <summary>
/// The character editor's screen controls are about the character the editor shows, not the selection.
/// </summary>
public sealed class EditorScreenCharacterTests
{
    /// <summary>
    /// The edited character is found in the snapshot; with none edited, or one not in the world, there is none.
    /// </summary>
    [Fact]
    public void EditedCharacterIsTheEditorsOwn()
    {
        var selected = new CharacterSnapshot(new CharacterId(0, 0), null, Vector3.Zero, 0, []);
        var edited = new CharacterSnapshot(new CharacterId(1, 0), null, Vector3.Zero, 0, []);
        var snapshot = new WorldSnapshot(0, [selected, edited]);

        Assert.Same(edited, PlayerInterface.EditedCharacter(snapshot, edited.Id));
        Assert.Null(PlayerInterface.EditedCharacter(snapshot, null));
        Assert.Null(PlayerInterface.EditedCharacter(snapshot, new CharacterId(7, 0)));
    }

    /// <summary>
    /// Starting a new game while the character editor is open creates a new world epoch whose first character reuses slot 0; the cached stage
    /// platform and editor bar must not match across epochs (#3562).
    /// </summary>
    [Fact]
    public void Editor_platform_and_bar_invalidate_when_world_epoch_changes()
    {
        var first = new CharacterId(0, 1);

        Assert.True(CharacterEditorHost.PlatformMatches((1, first), 1, first));
        Assert.False(CharacterEditorHost.PlatformMatches((1, first), 2, first));
        Assert.False(CharacterEditorHost.PlatformMatches(null, 1, first));

        Assert.True(EditorBarScene.BarMatchesEpoch(1, 1));
        Assert.False(EditorBarScene.BarMatchesEpoch(1, 2));
        Assert.False(EditorBarScene.BarMatchesEpoch(-1, 0));
    }
}
