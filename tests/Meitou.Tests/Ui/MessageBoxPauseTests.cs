using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Title;
using Meitou.Game.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// The world's menu pause around a message box with a text input (<see cref="PlayerInterface.PromptText"/>, the building Rename box): the box
/// pauses the world while open, and closing it by any button lets it run again.
/// </summary>
public class MessageBoxPauseTests
{
    /// <summary>
    /// RENAME runs the prompt with the typed text and lifts the pause the prompt set. Catches a box closed by its button that leaves the world
    /// paused with no PAUSE shown and Space unable to resume.
    /// </summary>
    [Fact]
    public void Confirming_a_text_prompt_lets_the_world_run_again()
    {
        using var session = Session();
        var ui = Interface(session);
        string? named = null;

        ui.PromptText("RENAME", "hint", "Rename", "Hut", 40, name => named = name, "RENAME", "CANCEL");
        Assert.True(session.Simulation.RequestedPause);
        ui.Frontend.HandleFrontendAction(new("message", MessageTextInput.Box, "text", "Water store"));
        ui.Frontend.HandleFrontendAction(new("message", "ButtonA", "click"));

        Assert.Equal("Water store", named);
        Assert.False(session.Simulation.RequestedPause);
    }

    /// <summary>
    /// CANCEL closes the prompt without running it and lifts its pause. Catches the pause kept after a cancelled prompt.
    /// </summary>
    [Fact]
    public void Cancelling_a_text_prompt_lets_the_world_run_again()
    {
        using var session = Session();
        var ui = Interface(session);
        bool ran = false;

        ui.PromptText("RENAME", "hint", "Rename", "Hut", 40, _ => ran = true, "RENAME", "CANCEL");
        ui.Frontend.HandleFrontendAction(new("message", "ButtonB", "click"));

        Assert.False(ran);
        Assert.False(session.Simulation.RequestedPause);
    }

    /// <summary>
    /// A prompt whose RENAME opens another prompt keeps the world paused for the new one. Catches the pause lifted under a box still open.
    /// </summary>
    [Fact]
    public void A_prompt_opened_by_a_prompts_choice_keeps_the_world_paused()
    {
        using var session = Session();
        var ui = Interface(session);

        ui.PromptText("FIRST", "hint", "Name", "", 40, _ => SecondPrompt(ui), "OK", "CANCEL");
        ui.Frontend.HandleFrontendAction(new("message", "ButtonA", "click"));

        Assert.True(ui.FaithfulScreens.IsOpen("message"));
        Assert.True(session.Simulation.RequestedPause);
    }

    /// <summary>
    /// A box the game closes itself (<see cref="PlayerInterface.CloseMessageBox"/>) lifts the pause too. Catches the pause kept after it.
    /// </summary>
    [Fact]
    public void A_prompt_the_game_closes_lets_the_world_run_again()
    {
        using var session = Session();
        var ui = Interface(session);

        ui.PromptText("RENAME", "hint", "Rename", "Hut", 40, _ => { }, "RENAME", "CANCEL");
        ui.CloseMessageBox(ui.Frontend.PendingConfirmation);

        Assert.False(session.Simulation.RequestedPause);
    }

    /// <summary>
    /// Opens a second prompt that does nothing.
    /// </summary>
    static void SecondPrompt(PlayerInterface ui) => ui.PromptText("SECOND", "hint", "Name", "", 40, _ => { }, "OK", "CANCEL");

    /// <summary>
    /// An empty world session.
    /// </summary>
    static WorldSession Session() => new(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0);

    /// <summary>
    /// An interface whose screens hold only the modal message box (an empty layout: the test presses its buttons by event).
    /// </summary>
    static PlayerInterface Interface(WorldSession session)
    {
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position) { Width = 1600, Height = 900 };
        ui.FaithfulScreens = new(new MyGuiResources());
        ui.FaithfulScreens.Register("message", new MyGuiLayout("3.2.0", []), modal: true);
        return ui;
    }
}
