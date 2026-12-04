namespace Meitou.Localisation;

/// <summary>
/// What a mod's dialogue token resolver is asked (<see cref="DialogueTokens"/>): the <paramref name="Token"/> name between the slashes (trimmed, as
/// the game reads it), the string id of the dialogue <paramref name="Line"/> whose text holds it (a word swap's line for a token inside one), and
/// who says it to whom (<paramref name="Dialogue"/>).
/// </summary>
public sealed record DialogueTokenContext(string Token, string Line, ShownDialogue Dialogue);

/// <summary>
/// The mods' dialogue token resolvers (docs/modding.md "Shown text"): asked for a <c>/NAME/</c> in a dialogue line as shown that the game gives no
/// value (not one of its own tokens, no WORD_SWAPS record of that name), whether the game's text or a mod's text source put it there. In
/// registration order; the first answer that is not null is the token's text. Display only: the game's own text, which every decision reads, keeps
/// the token empty. Free when no mod adds one (one check). Asked each time a line is said, not kept, from any thread, one at a time.
/// </summary>
public static class DialogueTokens
{
    /// <summary>
    /// The resolvers, with the interface that registered them and their owners, in registration order; replaced whole on a change.
    /// </summary>
    static volatile (object Host, string Owner, Func<DialogueTokenContext, string?> Resolver)[] s_resolvers = [];

    /// <summary>
    /// Held while the resolvers are changed or asked, so they run one at a time.
    /// </summary>
    static readonly Lock Asking = new();

    /// <summary>
    /// True on a thread inside a resolver, so a resolver that shows a dialogue line itself gets no mod tokens.
    /// </summary>
    [ThreadStatic] static bool s_inside;

    /// <summary>
    /// Told when a resolver throws and is dropped: the interface that added it, its owner, what it was asked and the error. May be called on any
    /// thread.
    /// </summary>
    public static event Action<object, string, DialogueTokenContext, Exception>? Dropped;

    /// <summary>
    /// Whether any mod adds a resolver.
    /// </summary>
    public static bool Any => s_resolvers.Length > 0;

    /// <summary>
    /// Adds <paramref name="owner"/>'s resolver after the others, for the interface <paramref name="host"/>; an earlier interface's resolvers are
    /// dropped, as <see cref="ShownText.Add(object, string, Func{ShownTextContext, string?})"/> drops its sources.
    /// </summary>
    public static void Add(object host, string owner, Func<DialogueTokenContext, string?> resolver)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(resolver);
        lock (Asking)
        {
            s_resolvers = [.. Array.FindAll(s_resolvers, r => ReferenceEquals(r.Host, host)), (host, owner, resolver)];
        }
    }

    /// <summary>
    /// Removes the resolvers <paramref name="owner"/> added for <paramref name="host"/>.
    /// </summary>
    public static void Remove(object host, string owner)
    {
        lock (Asking)
        {
            s_resolvers = Array.FindAll(s_resolvers, r => !ReferenceEquals(r.Host, host) || r.Owner != owner);
        }
    }

    /// <summary>
    /// Removes every resolver added for <paramref name="host"/> (an interface that is done).
    /// </summary>
    public static void Remove(object host)
    {
        lock (Asking)
        {
            s_resolvers = Array.FindAll(s_resolvers, r => !ReferenceEquals(r.Host, host));
        }
    }

    /// <summary>
    /// The text of <paramref name="token"/> in dialogue line <paramref name="line"/> said as <paramref name="dialogue"/> tells: the first resolver's
    /// answer that is not null, cut to <see cref="ShownText.MaxText"/>; null when none answers. A resolver that throws is dropped and reported
    /// through <see cref="Dropped"/>.
    /// </summary>
    public static string? Resolve(string token, string line, ShownDialogue dialogue)
    {
        if (s_resolvers.Length == 0 || s_inside) return null;

        var context = new DialogueTokenContext(token, line, dialogue);
        lock (Asking)
        {
            s_inside = true;
            try
            {
                foreach (var (host, owner, resolver) in s_resolvers)
                    if (AskOne(host, owner, resolver, context) is { } text) return ShownText.Cut(text, ShownText.MaxText);
            }
            finally
            {
                s_inside = false;
            }
        }

        return null;
    }

    /// <summary>
    /// One resolver's answer to <paramref name="context"/>; null when it gives none or throws (then it is dropped and reported).
    /// </summary>
    static string? AskOne(object host, string owner, Func<DialogueTokenContext, string?> resolver, DialogueTokenContext context)
    {
        try
        {
            return resolver(context);
        }
        catch (Exception e)
        {
            s_resolvers = Array.FindAll(s_resolvers, r => !ReferenceEquals(r.Resolver, resolver));
            Dropped?.Invoke(host, owner, context, e);
            return null;
        }
    }
}
