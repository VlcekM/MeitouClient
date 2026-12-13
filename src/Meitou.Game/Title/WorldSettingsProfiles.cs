using System.Text.Json;
using Meitou.Content;

namespace Meitou.Game.Title;

/// <summary>
/// Saved world-settings profiles (<c>%LOCALAPPDATA%/Meitou/world-settings-profiles.json</c>): named snapshots of <see cref="NewGameSettings"/>
/// sliders and ticks that players can create, apply, overwrite and delete from the New Game and Import dialogs.
/// </summary>
internal sealed class WorldSettingsProfiles
{
    #region Types

    /// <summary>
    /// A named world-settings profile holding slider multipliers and tick states keyed by their <see cref="NewGameSettings"/> CAMERA keys.
    /// </summary>
    public sealed class Profile
    {
        /// <summary>
        /// The display name shown in the profile picker.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Slider values keyed by <see cref="NewGameSettings.Option.Key"/>.
        /// </summary>
        public Dictionary<string, float> Values { get; set; } = [];

        /// <summary>
        /// Tick states keyed by <see cref="NewGameSettings.Tick.Key"/>.
        /// </summary>
        public Dictionary<string, bool> Ticks { get; set; } = [];
    }

    /// <summary>
    /// Root JSON envelope written to disk.
    /// </summary>
    sealed class Saved
    {
        /// <summary>
        /// The saved profiles in user order.
        /// </summary>
        public List<Profile>? Profiles { get; set; }
    }

    #endregion

    #region Fields & Properties

    /// <summary>
    /// Default file path under <see cref="DataFolder.Root"/>.
    /// </summary>
    public static string DefaultFile => DataFolder.Folder("world-settings-profiles.json");

    /// <summary>
    /// Indented JSON serializer options shared across saves.
    /// </summary>
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Path this store reads from and writes to.
    /// </summary>
    readonly string _filePath;

    /// <summary>
    /// Backing list of saved profiles.
    /// </summary>
    readonly List<Profile> _profiles = [];

    /// <summary>
    /// Whether <see cref="Load"/> has already run on this store.
    /// </summary>
    bool _loaded;

    /// <summary>
    /// Creates a store backed by <paramref name="filePath"/> (defaults to <see cref="DefaultFile"/>).
    /// </summary>
    public WorldSettingsProfiles(string? filePath = null) => _filePath = filePath ?? DefaultFile;

    /// <summary>
    /// The saved profiles, loading from disk on first access.
    /// </summary>
    public IReadOnlyList<Profile> Profiles
    {
        get
        {
            EnsureLoaded();
            return _profiles;
        }
    }

    #endregion

    #region Operations

    /// <summary>
    /// Saves <paramref name="settings"/> under <paramref name="name"/>, updating an existing profile of the same name (case-insensitive) in place
    /// or appending a new one. Returns the saved profile's index, or <c>-1</c> when <paramref name="name"/> is blank.
    /// </summary>
    public int SaveProfile(string name, NewGameSettings settings)
    {
        EnsureLoaded();

        string trimmed = name.Trim();
        if (trimmed.Length == 0) return -1;

        var values = new Dictionary<string, float>(NewGameSettings.Options.Length);
        for (int i = 0; i < NewGameSettings.Options.Length; i++)
            values[NewGameSettings.Options[i].Key] = settings[i];

        var ticks = new Dictionary<string, bool>(NewGameSettings.Ticks.Length);
        for (int i = 0; i < NewGameSettings.Ticks.Length; i++)
            ticks[NewGameSettings.Ticks[i].Key] = settings.Ticked(i);

        int existing = _profiles.FindIndex(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            _profiles[existing].Name = trimmed;
            _profiles[existing].Values = values;
            _profiles[existing].Ticks = ticks;
        }
        else
        {
            existing = _profiles.Count;
            _profiles.Add(new Profile { Name = trimmed, Values = values, Ticks = ticks });
        }

        Save();
        return existing;
    }

    /// <summary>
    /// Removes the profile at <paramref name="index"/> and persists the change; returns whether a profile was removed.
    /// </summary>
    public bool DeleteProfile(int index)
    {
        EnsureLoaded();
        if (index < 0 || index >= _profiles.Count) return false;

        _profiles.RemoveAt(index);
        Save();
        return true;
    }

    /// <summary>
    /// Builds a <see cref="NewGameSettings"/> from <paramref name="profile"/>, clamping sliders to their valid ranges and falling back to defaults
    /// for any missing keys.
    /// </summary>
    public static NewGameSettings ToSettings(Profile profile)
    {
        var settings = new NewGameSettings();
        for (int i = 0; i < NewGameSettings.Options.Length; i++)
        {
            if (profile.Values.TryGetValue(NewGameSettings.Options[i].Key, out float v))
                settings = settings.Set(i, v);
        }

        for (int i = 0; i < NewGameSettings.Ticks.Length; i++)
        {
            if (profile.Ticks.TryGetValue(NewGameSettings.Ticks[i].Key, out bool b))
                settings = settings.SetTick(i, b);
        }

        return settings;
    }

    /// <summary>
    /// Returns the index of the first saved profile whose values match <paramref name="settings"/>, or <c>-1</c> if none match.
    /// </summary>
    public int FindMatching(NewGameSettings settings)
    {
        EnsureLoaded();
        for (int i = 0; i < _profiles.Count; i++)
        {
            if (ToSettings(_profiles[i]).Matches(settings))
                return i;
        }

        return -1;
    }

    #endregion

    #region Persistence

    /// <summary>
    /// Loads profiles from disk once.
    /// </summary>
    void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        Load();
    }

    /// <summary>
    /// Reads <see cref="_filePath"/>. An unreadable JSON file is reported and moved aside to <c>.bad</c> so the next save does not destroy it.
    /// </summary>
    void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;

            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_filePath));
            _profiles.Clear();
            if (saved?.Profiles is null) return;

            foreach (var p in saved.Profiles)
            {
                if (p is null || string.IsNullOrWhiteSpace(p.Name)) continue;
                _profiles.Add(new Profile
                {
                    Name = p.Name.Trim(),
                    Values = p.Values ?? [],
                    Ticks = p.Ticks ?? [],
                });
            }
        }
        catch (JsonException e)
        {
            Console.WriteLine($"world-profiles cannot read {_filePath}: {e.Message}; kept as {_filePath}.bad");
            try
            {
                File.Move(_filePath, _filePath + ".bad", overwrite: true);
            }
            catch (Exception moved) when (moved is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"world-profiles cannot move {_filePath} aside: {moved.Message}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"world-profiles cannot read {_filePath}: {e.Message}");
        }
    }

    /// <summary>
    /// Atomically writes <see cref="_profiles"/> to <see cref="_filePath"/>.
    /// </summary>
    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var json = JsonSerializer.Serialize(new Saved { Profiles = _profiles }, JsonOptions);
            AtomicFile.WriteAllText(_filePath, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"world-profiles cannot write {_filePath}: {e.Message}");
        }
    }

    #endregion
}
