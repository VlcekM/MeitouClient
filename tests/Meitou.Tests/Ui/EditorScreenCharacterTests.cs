using System.Numerics;
using Meitou.Game;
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
}
