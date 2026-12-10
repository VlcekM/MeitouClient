using System.Globalization;
using Meitou.Data.Gameplay.Dialogue;

namespace Meitou.Simulation.Dialogue;

/// <summary>
/// The dialogue system's bail list, and the events and queries other systems use.
/// </summary>
public sealed partial class DialogueSystem
{
    #region Bail list

    /// <summary>
    /// DA_CHOOSE_PRISONER_BAIL.
    /// </summary>
    const int ChoosePrisonerBail = 43;

    /// <summary>
    /// DA_CHOOSE_PRISONER_BAIL: the desk and talker whose bail list opens when the conversation ends (null: none).
    /// </summary>
    (CharacterId Npc, CharacterId Player)? _bailAfter;

    /// <summary>
    /// The prisoners of the bail list on show (null: none).
    /// </summary>
    List<CharacterId>? _bailList;

    /// <summary>
    /// The bail list (DA 43 <c>CHOOSE_PRISONER_BAIL</c>, the original's <c>CharacterTrading_PrisonerBailout</c> window, docs/game/economy.md 11.5):
    /// the conversation window again, the speaker saying "Pay Bounty", one choice per prisoner it offers
    /// (<see cref="Crime.ArrestSystem.BailOffers"/>) with its price, and <c>[Leave]</c>. Engine stand-in for the trading window.
    /// </summary>
    void OpenBail(World world)
    {
        if (_bailAfter is not { } b || Arrests is null) return;
        _bailAfter = null;
        var table = world.Characters;
        if (!table.TryResolveNext(b.Npc, out int n) || !Awake(table, n)) return;
        var offers = Arrests.BailOffers(world, b.Npc, b.Player);
        var c = new Conversation
        {
            Npc = b.Npc,
            Player = b.Player,
            Event = DialogueEvents.PlayerTalkToMe,
            Speaker = b.Npc,
            Text = Loc.Tr("Pay Bounty"),
        };
        foreach (var (prisoner, name, price) in offers)
        {
            // the button shows the prisoner's name as the mods' text sources show it
            string cost = $" (c.{price.ToString("N0", CultureInfo.InvariantCulture)})";
            c.Choices.Add((null, name + cost, ShownText.Any ? world.ShownName(prisoner, ShownPlace.Dialogue) + cost : null));
        }
        c.Choices.Add((null, LeaveChoice, null));
        if (offers.Count == 0) world.PostAbout(Cold(world, b.Player), Loc.Tr("Nobody here to bail out."));
        _bailList = [.. offers.Select(o => o.Prisoner)];
        _opens[c.Seat] = c;
    }

    /// <summary>
    /// A click in the bail list: the prisoner's bail paid by the talker's faction
    /// (<see cref="Crime.ArrestSystem.PayBail(World, CharacterId, CharacterId)"/>), then the window closes.
    /// </summary>
    void ChooseBail(World world, Conversation c, int index)
    {
        if (_bailList is { } list && (uint)index < (uint)list.Count) Arrests?.PayBail(world, list[index], c.Player);
        c.Ended = true;
    }

    #endregion

    #region Events and queries for other systems

    /// <summary>
    /// Fires <paramref name="ev"/> at <paramref name="npc"/> now, with <paramref name="target"/> as its partner (<c>FUN_140684990</c>; the police's
    /// spotting, event 44, and the engine's slave catching, 36): a line of its list for the event said as a speech bubble, its effects at once.
    /// Returns whether a line was said; false while the event lines are off (<see cref="DialogueSettings.AmbientEvents"/>).
    /// </summary>
    public bool FireEvent(World world, CharacterId npc, CharacterId target, int ev) => Settings.AmbientEvents && Fire(world, npc, target, ev);

    /// <summary>
    /// Whether <paramref name="npc"/> is saying a line, is in the open conversation or is on its order 102 (walking up to talk, DA 2).
    /// </summary>
    public bool Engages(CharacterId npc) => OpenWithNpc(npc) is not null || BubbleOf(npc) || _npcApproaches.Has(npc);

    #endregion
}
