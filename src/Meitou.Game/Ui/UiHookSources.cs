namespace Meitou.Game.Ui;

/// <summary>
/// How a hook names itself in <see cref="UiDiagnostic"/> reports: its <see cref="Operation"/> label, the exception thrown when a source returns an
/// invalid item, and the exception reported once when an extension's items pass the hook's limit.
/// </summary>
readonly record struct UiHookDiagnostic
{
    /// <summary>
    /// The hook's diagnostic operation label (before <c>" (dropped)"</c> or <c>" (past the limit, left out)"</c>).
    /// </summary>
    public string Operation { get; }

    /// <summary>
    /// Builds the exception thrown when a source returns an invalid item; null for hooks that validate inside their own step.
    /// </summary>
    public Func<Exception>? Invalid { get; init; }

    /// <summary>
    /// Builds the exception reported once when an extension's items are left out past a limit; null for unbounded hooks.
    /// </summary>
    public Func<Exception>? Cut { get; init; }

    /// <summary>
    /// Creates a hook diagnostic descriptor for <paramref name="operation"/>.
    /// </summary>
    public UiHookDiagnostic(string operation) => Operation = operation;
}

/// <summary>
/// Guarded walks and collection over the interface hooks' registered sources: each walks a snapshot of the list (so a source may register or
/// dispose), removes a source that throws and reports it once as a <see cref="UiDiagnostic"/>, and for bounded hooks reports an extension's cut past
/// the limit once.
/// </summary>
static class UiHookSources
{
    /// <summary>
    /// Runs <paramref name="step"/> for each entry in a copy of <paramref name="sources"/>; an entry that throws is removed from
    /// <paramref name="sources"/> and reported once through <paramref name="report"/> under <paramref name="operation"/> with <c>" (dropped)"</c>.
    /// </summary>
    public static void Walk<TEntry>(List<TEntry> sources, Func<TEntry, string> owner, Func<TEntry, string> operation,
        Action<UiDiagnostic>? report, Action<TEntry> step)
    {
        if (sources.Count == 0) return;

        foreach (var entry in sources.ToArray())
        {
            try
            {
                step(entry);
            }
            catch (Exception e)
            {
                sources.Remove(entry);
                report?.Invoke(new UiDiagnostic(owner(entry), operation(entry) + " (dropped)", e));
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="step"/> for each source in a copy of <paramref name="sources"/>; a source that throws is removed and reported once under
    /// <paramref name="diagnostic"/> with <c>" (dropped)"</c>.
    /// </summary>
    public static void Walk<TSource>(List<(string Owner, TSource Source)> sources, UiHookDiagnostic diagnostic, Action<UiDiagnostic>? report,
        Action<(string Owner, TSource Source)> step) =>
        Walk(sources, static e => e.Owner, _ => diagnostic.Operation, report, step);

    /// <summary>
    /// Hands each handler in a copy of <paramref name="handlers"/> to <paramref name="handle"/> until one answers true; a handler that throws is
    /// removed and reported once under <paramref name="diagnostic"/> with <c>" (dropped)"</c>.
    /// </summary>
    public static bool Any<THandler>(List<(string Owner, THandler Handler)> handlers, UiHookDiagnostic diagnostic, Action<UiDiagnostic>? report,
        Func<THandler, bool> handle)
    {
        if (handlers.Count == 0) return false;

        foreach (var entry in handlers.ToArray())
        {
            try
            {
                if (handle(entry.Handler)) return true;
            }
            catch (Exception e)
            {
                handlers.Remove(entry);
                report?.Invoke(new UiDiagnostic(entry.Owner, diagnostic.Operation + " (dropped)", e));
            }
        }

        return false;
    }

    /// <summary>
    /// Collects the items of <paramref name="sources"/> for <paramref name="context"/> in registration order (a copy of the sources is walked). A
    /// source that throws, or gives an item <paramref name="valid"/> refuses, is reported once under <paramref name="diagnostic"/> and dropped.
    /// </summary>
    public static List<T> Collect<TContext, T>(List<(string Owner, Func<TContext, IEnumerable<T>> Source)> sources, TContext context,
        UiHookDiagnostic diagnostic, Func<T?, bool> valid, Func<string, T, T> shown, Action<UiDiagnostic>? report)
    {
        var items = new List<T>();
        Walk(sources, diagnostic, report, entry =>
        {
            var added = entry.Source(context).ToList();
            if (!added.All(i => valid(i)))
                throw InvalidError(diagnostic);

            items.AddRange(added.Select(i => shown(entry.Owner, i)));
        });

        return items;
    }

    /// <summary>
    /// Collects at most <paramref name="max"/> items of <paramref name="sources"/> for <paramref name="context"/> together in registration order (a
    /// copy of the sources is walked). A source that throws, or gives an item <paramref name="valid"/> refuses, is reported once under
    /// <paramref name="diagnostic"/> and dropped; one whose items pass <paramref name="max"/> keeps those that fit, the rest left out and reported
    /// once per extension and kind in <paramref name="cut"/>.
    /// </summary>
    public static List<T> Collect<TContext, T>(List<(string Owner, Func<TContext, IEnumerable<T>> Source)> sources, TContext context, int max,
        UiHookDiagnostic diagnostic, Func<T?, bool> valid, Func<string, T, T> shown, HashSet<(string Owner, string What)> cut,
        Action<UiDiagnostic>? report)
    {
        var items = new List<T>();
        Walk(sources, diagnostic, report, entry =>
        {
            var added = entry.Source(context)
                .Take(max + 1)
                .ToList();
            if (!added.All(i => valid(i)))
                throw InvalidError(diagnostic);

            int room = max - items.Count;
            if (added.Count > room) ReportCut(cut, entry.Owner, diagnostic, report);
            items.AddRange(added
                .Take(room)
                .Select(i => shown(entry.Owner, i)));
        });

        return items;
    }

    /// <summary>
    /// Reports once per <paramref name="owner"/> and <paramref name="diagnostic"/> in <paramref name="cut"/> that some of its items were left out
    /// past the hook's limit.
    /// </summary>
    public static void ReportCut(HashSet<(string Owner, string What)> cut, string owner, UiHookDiagnostic diagnostic, Action<UiDiagnostic>? report)
    {
        if (!cut.Add((owner, diagnostic.Operation))) return;

        var error = diagnostic.Cut?.Invoke() ?? new InvalidOperationException($"{diagnostic.Operation} past the limit; the rest are left out.");
        report?.Invoke(new UiDiagnostic(owner, diagnostic.Operation + " (past the limit, left out)", error));
    }

    /// <summary>
    /// Builds the invalid-item exception for <paramref name="diagnostic"/>.
    /// </summary>
    static Exception InvalidError(UiHookDiagnostic diagnostic) =>
        diagnostic.Invalid?.Invoke() ?? new InvalidOperationException($"Invalid {diagnostic.Operation}.");
}
