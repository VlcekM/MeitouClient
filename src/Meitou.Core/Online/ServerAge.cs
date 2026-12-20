using Meitou.Localisation;

namespace Meitou.Online;

/// <summary>
/// The server list's "last joined" column. Kept out of <see cref="ServerText"/>, which the services link and which must use nothing but
/// the base library.
/// </summary>
public static class ServerAge
{
    /// <summary>
    /// Formats when a server was last joined relative to <paramref name="nowUtc"/> (e.g. "Just now", "12m ago", "3h ago", "5d ago");
    /// a dash when never joined.
    /// </summary>
    public static string TimeAgo(DateTime? usedUtc, DateTime nowUtc, Func<string, object?[], string> translate)
    {
        if (usedUtc is not { } used) return "-";

        var age = nowUtc - used;
        if (age.TotalSeconds < 60) return translate(Loc.Mark("Just now"), []);
        if (age.TotalMinutes < 60) return translate(Loc.Mark("{1}m ago"), [(int)age.TotalMinutes]);
        if (age.TotalHours < 24) return translate(Loc.Mark("{1}h ago"), [(int)age.TotalHours]);
        if (age.TotalDays < 30) return translate(Loc.Mark("{1}d ago"), [(int)age.TotalDays]);
        if (age.TotalDays < 365) return translate(Loc.Mark("{1}mo ago"), [(int)(age.TotalDays / 30)]);

        return translate(Loc.Mark("{1}y ago"), [(int)(age.TotalDays / 365)]);
    }
}
