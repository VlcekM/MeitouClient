using System.Globalization;
using System.Text.Json;

namespace Meitou.Translation;

/// <summary>
/// The characters a paid translation service may be sent in a day (UTC), shared by everything that sends through one service: what was sent
/// today is kept in a file, so a restart does not start the day again. Services bill by the character sent, so this is the player's spending cap.
/// </summary>
public sealed class TranslationAllowance
{
    #region State

    /// <summary>
    /// Held while the day's count is read or changed.
    /// </summary>
    readonly Lock _counting = new();

    /// <summary>
    /// The file the day's count is kept in; null for none.
    /// </summary>
    readonly string? _file;

    /// <summary>
    /// The time now, in UTC.
    /// </summary>
    readonly Func<DateTime> _clock;

    /// <summary>
    /// The day counted (<c>yyyy-MM-dd</c>, UTC); "" before the first count.
    /// </summary>
    string _day = "";

    /// <summary>
    /// The characters sent on <see cref="_day"/>.
    /// </summary>
    long _used;

    /// <summary>
    /// Allows <paramref name="perDay"/> characters a day (0: no limit), counted in <paramref name="file"/> (null: only while running), by
    /// <paramref name="clock"/> (null: the system's UTC time).
    /// </summary>
    public TranslationAllowance(long perDay, string? file, Func<DateTime>? clock = null)
    {
        PerDay = Math.Max(0, perDay);
        _file = file;
        _clock = clock ?? (() => DateTime.UtcNow);
        Load();
    }

    /// <summary>
    /// The characters allowed a day; 0 for no limit.
    /// </summary>
    public long PerDay { get; }

    /// <summary>
    /// The characters sent today.
    /// </summary>
    public long UsedToday
    {
        get
        {
            lock (_counting)
            {
                Roll();
                return _used;
            }
        }
    }

    #endregion

    #region Taking

    /// <summary>
    /// How many more characters may be sent today; <see cref="long.MaxValue"/> with no limit.
    /// </summary>
    public long Left()
    {
        if (PerDay == 0) return long.MaxValue;

        lock (_counting)
        {
            Roll();
            return Math.Max(0, PerDay - _used);
        }
    }

    /// <summary>
    /// Counts <paramref name="chars"/> as sent if today's allowance has room for them; false (nothing counted) if not.
    /// </summary>
    public bool TryTake(long chars)
    {
        lock (_counting)
        {
            Roll();
            if (PerDay > 0 && _used + chars > PerDay) return false;

            _used += chars;
            Save();
            return true;
        }
    }

    /// <summary>
    /// Takes back <paramref name="chars"/> counted today for a request the service refused (a refused request is not billed).
    /// </summary>
    public void Refund(long chars)
    {
        lock (_counting)
        {
            Roll();
            _used = Math.Max(0, _used - chars);
            Save();
        }
    }

    /// <summary>
    /// Starts the count again when the day has changed.
    /// </summary>
    void Roll()
    {
        string today = Today();
        if (today == _day) return;

        _day = today;
        _used = 0;
    }

    /// <summary>
    /// Today's date, in UTC.
    /// </summary>
    string Today() => _clock().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    #endregion

    #region Kept

    /// <summary>
    /// Reads the day's count from the file (<c>{"day", "chars"}</c>); a missing or unreadable file counts nothing.
    /// </summary>
    void Load()
    {
        if (_file is null || !File.Exists(_file)) return;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(_file));
            var root = document.RootElement;
            if (root.TryGetProperty("day", out var day) && root.TryGetProperty("chars", out var chars) && day.GetString() is { } kept)
            {
                _day = kept;
                _used = Math.Max(0, chars.GetInt64());
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException)
        {
            Console.WriteLine($"machine translation: could not read {_file}: {e.Message}");
        }
    }

    /// <summary>
    /// Writes the day's count to the file.
    /// </summary>
    void Save()
    {
        if (_file is null) return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            File.WriteAllText(_file, $"{{\"day\":\"{_day}\",\"chars\":{_used.ToString(CultureInfo.InvariantCulture)}}}");
        }
        catch (IOException e)
        {
            Console.WriteLine($"machine translation: could not write {_file}: {e.Message}");
        }
    }

    #endregion
}
