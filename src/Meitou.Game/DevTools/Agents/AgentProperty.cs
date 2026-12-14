using System.Globalization;
using System.Text;
using System.Text.Json;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, property gifts between human factions (docs/agent-playtest.md "Seats", docs/simulation.md "Property transfer"):
/// <c>property-offer</c>, <c>property-accept</c>, <c>property-decline</c>, <c>property-cancel</c> and <c>property-claim</c> send the simulation's
/// <see cref="PropertyCommand"/>s, <c>property-offers</c> lists the open offers. As the clan commands (<see cref="AgentClans"/>): in a world the first
/// argument is the seat that gives the command; on a replica the commands are the connection's own seat's and go through the server's gate.
/// </summary>
sealed class AgentProperty(GameHost host, AgentSeats seats, AgentClans clans)
{
    #region Commands

    /// <summary>
    /// Registers the property commands with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("property-offer", "property-offer [<seat>] town:<number>|house:<building key>|plot:<number>:<site id> <faction index>", "the seat "
            + "offers an outpost of its faction, a town house it bought, or a house of an outpost it holds, to another human faction played by a seat",
            ControlOffer);
        add("property-accept", "property-accept [<seat>] <offer>", "the seat takes an offer made to its faction: the property becomes its faction's "
            + "if nothing in it changed", ControlAccept);
        add("property-decline", "property-decline [<seat>] <offer>", "the seat turns down an offer made to its faction", ControlDecline);
        add("property-cancel", "property-cancel [<seat>] <offer>", "the seat withdraws an offer its faction made", ControlCancel);
        add("property-claim", "property-claim [<seat>] [town:<number>|house:<building key>]", "the seat claims a property a dissolved clan "
            + "abandoned (default on a replica: the one of the building its panel shows)", ControlClaim);
        add("property-offers", "property-offers [<seat>]", "JSON of the open property offers (in a world all of them, or the seat's faction's; on a "
            + "replica its own faction's): id, property, name, factions, ticks left and what it includes", ControlOffers);
    }

    /// <summary>
    /// The <c>property-offer</c> command.
    /// </summary>
    void ControlOffer(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (!clans.TrySeat(args, con, out int seat, out int next)) return;
        if (args.Count != next + 2 || ParseProperty(args[next]) is not { } property
            || !int.TryParse(args[next + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int to))
        {
            con.Error("usage: property-offer [<seat>] town:<number>|house:<building key>|plot:<number>:<site id> <faction index>");
            return;
        }

        int faction = clans.FactionOf(seat);
        int last = OffersOf(seat).Select(o => o.Id).DefaultIfEmpty(0).Max();
        clans.Send(con, new PropertyOfferCommand(property, to) { Tick = seats.Tick, Seat = Math.Max(seat, 0) },
            () => OffersOf(seat).FirstOrDefault(o => o.Id > last && o.Property == property && o.From == faction) is { Id: > 0 } made
                ? $"offer {made.Id} made"
                : null,
            "no offer made (see the faction's messages)");
    }

    /// <summary>
    /// The <c>property-accept</c> command.
    /// </summary>
    void ControlAccept(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryOffer(args, con, "property-accept", out int seat, out int id)) return;
        if (OffersOf(seat).FirstOrDefault(o => o.Id == id) is not { Id: > 0 } offer)
        {
            con.Error($"no open offer {id}");
            return;
        }

        clans.Send(con, new PropertyAcceptCommand(id, offer.Property) { Tick = seats.Tick, Seat = Math.Max(seat, 0) }, Closed(seat, id),
            "the offer is still open (see the faction's messages)");
    }

    /// <summary>
    /// The <c>property-decline</c> command.
    /// </summary>
    void ControlDecline(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryOffer(args, con, "property-decline", out int seat, out int id)) return;

        clans.Send(con, new PropertyDeclineCommand(id) { Tick = seats.Tick, Seat = Math.Max(seat, 0) }, Closed(seat, id),
            "the offer is still open (see the faction's messages)");
    }

    /// <summary>
    /// The <c>property-cancel</c> command.
    /// </summary>
    void ControlCancel(IReadOnlyList<string> args, DevConsole con)
    {
        if (!TryOffer(args, con, "property-cancel", out int seat, out int id)) return;

        clans.Send(con, new PropertyCancelCommand(id) { Tick = seats.Tick, Seat = Math.Max(seat, 0) }, Closed(seat, id),
            "the offer is still open (see the faction's messages)");
    }

    /// <summary>
    /// The <c>property-claim</c> command: replies once the property is the seat's faction's.
    /// </summary>
    void ControlClaim(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con) || !clans.TrySeat(args, con, out int seat, out int next)) return;

        var shown = clans.InWorld ? null : host.Session.CurrentSnapshot.ClaimableProperty?.Property;
        if (args.Count > next + 1 || (args.Count == next + 1 ? ParseProperty(args[next]) : shown) is not { } property)
        {
            con.Error("usage: property-claim [<seat>] [town:<number>|house:<building key>] (no claimable property shown)");
            return;
        }

        int faction = clans.FactionOf(seat);
        clans.Send(con, new PropertyClaimCommand(property) { Tick = seats.Tick, Seat = Math.Max(seat, 0) },
            () => Owns(faction, property) ? "claimed" : null, "not claimed (see the faction's messages)");
    }

    /// <summary>
    /// Whether faction <paramref name="faction"/> owns <paramref name="property"/>: the world's owner, or on a replica the property the panel's
    /// building gives the viewer's faction (<see cref="WorldSnapshot.InspectedProperty"/>).
    /// </summary>
    bool Owns(int faction, PropertyRef property)
    {
        if (!clans.InWorld) return host.Session.CurrentSnapshot.InspectedProperty?.Property == property;

        return property.OwnerIn(host.LocalSession.World) == faction;
    }

    /// <summary>
    /// The <c>property-offers</c> command.
    /// </summary>
    void ControlOffers(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;

        int seat = clans.InWorld && args.Count > 0 && int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1;
        var offers = clans.InWorld && seat < 0 ? host.LocalSession.World.Players.Offers.Pending : OffersOf(seat);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            WriteOffers(w, "offers", offers, clans.InWorld ? host.LocalSession.World.Tick : host.Session.CurrentSnapshot.Tick);
            w.WriteEndObject();
        }

        host.AgentChannel.PrintData(con, Encoding.UTF8.GetString(stream.ToArray()));
    }

    #endregion

    #region Arguments and state

    /// <summary>
    /// The seat and the offer number of an accept, decline or cancel; false (with the usage printed) when they are not given.
    /// </summary>
    bool TryOffer(IReadOnlyList<string> args, DevConsole con, string name, out int seat, out int id)
    {
        (seat, id) = (-1, -1);
        if (!host.AgentWorld.Loaded(con) || !clans.TrySeat(args, con, out seat, out int next)) return false;
        if (args.Count == next + 1 && int.TryParse(args[next], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) return true;

        con.Error($"usage: {name} [<seat>] <offer>");
        return false;
    }

    /// <summary>
    /// The property <paramref name="text"/> names (<c>town:&lt;number&gt;</c>, <c>house:&lt;building key&gt;</c> or
    /// <c>plot:&lt;number&gt;:&lt;site id&gt;</c>, <see cref="Text"/>'s forms); null for none.
    /// </summary>
    static PropertyRef? ParseProperty(string text)
    {
        if (text.StartsWith("town:", StringComparison.Ordinal)
            && int.TryParse(text[5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int town) && town > 0)
            return PropertyRef.Outpost(town);
        if (text.StartsWith("plot:", StringComparison.Ordinal) && text[5..].Split(':', 2) is [var number, { Length: > 0 } site]
            && int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int outpost) && outpost > 0)
            return PropertyRef.Plot(outpost, site);

        return text.StartsWith("house:", StringComparison.Ordinal) && text.Length > 6 ? PropertyRef.House(text[6..]) : null;
    }

    /// <summary>
    /// The open offers the faction <paramref name="seat"/> plays made or was made: the world's roster, or on a replica the snapshot's viewer's.
    /// </summary>
    IReadOnlyList<PropertyOffer> OffersOf(int seat) => clans.InWorld
        ? host.LocalSession.World.Players.Offers.Involving(clans.FactionOf(seat))
        : host.Session.CurrentSnapshot.Viewer.PropertyOffers;

    /// <summary>
    /// The reply of an answer to offer <paramref name="id"/>: done once the offer is no longer open.
    /// </summary>
    Func<string?> Closed(int seat, int id) =>
        () => OffersOf(seat).Any(o => o.Id == id) ? null : $"offer {id} closed (the faction's messages say how)";

    #endregion

    #region Reply parts of the seats command

    /// <summary>
    /// Writes <paramref name="offers"/> as the array <paramref name="name"/>.
    /// </summary>
    internal static void WriteOffers(Utf8JsonWriter w, string name, IEnumerable<PropertyOffer> offers, long tick)
    {
        w.WriteStartArray(name);
        foreach (var offer in offers)
        {
            w.WriteStartObject();
            w.WriteNumber("id", offer.Id);
            w.WriteString("property", Text(offer.Property));
            w.WriteString("name", offer.Name);
            w.WriteNumber("from", offer.From);
            w.WriteNumber("to", offer.To);
            w.WriteNumber("seat", offer.Seat);
            w.WriteNumber("ticksLeft", offer.Expires - tick);
            WritePreview(w, offer.Preview);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The text the commands name <paramref name="property"/> by (<see cref="ParseProperty"/>'s forms).
    /// </summary>
    static string Text(PropertyRef property)
    {
        string town = property.Town.ToString(CultureInfo.InvariantCulture);
        if (property.IsOutpost) return "town:" + town;

        return property.IsPlot ? "plot:" + town + ":" + property.Building : "house:" + property.Building;
    }

    /// <summary>
    /// Writes what an offer includes as the object <c>includes</c>.
    /// </summary>
    static void WritePreview(Utf8JsonWriter w, PropertyPreview p)
    {
        w.WriteStartObject("includes");
        w.WriteNumber("buildings", p.Buildings);
        w.WriteNumber("unfinished", p.Unfinished);
        w.WriteNumber("furniture", p.Furniture);
        w.WriteNumber("storages", p.Storages);
        w.WriteNumber("items", p.Items);
        w.WriteNumber("rocks", p.Rocks);
        w.WriteEndObject();
    }

    #endregion
}
