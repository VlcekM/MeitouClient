using System.Security.Cryptography;
using Meitou.Content;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Host;

/// <summary>
/// Short-lived direct identities for a private benchmark. Replace the loaded copy's account references before roster restoration.
/// The bots must still prove possession of their new keys through the ordinary handshake.
/// </summary>
sealed class BenchmarkIdentities : IDisposable
{
    #region Isolated server

    /// <summary>
    /// Opt in by naming the temporary key bundle in the stage's private data directory.
    /// </summary>
    const string RemapVariable = "MEITOU_BENCH_REMAP";

    /// <summary>
    /// Only a dedicated loopback listener with a staged copy of the input save may remap accounts.
    /// </summary>
    static void CheckStage(GameOptions game, string path)
    {
        string? root = Environment.GetEnvironmentVariable(DataFolder.EnvironmentVariable);
        if (!game.Server || game.Listen is null || game.ListenBind != "127.0.0.1" || !game.NoSteamOnline
            || game.PlayerMode != PlayerMode.FreeClans || game.AdminPort is not null && game.AdminBind != "127.0.0.1")
        {
            throw new ArgumentException("Benchmark remapping requires an offline loopback clans server.");
        }

        if (root is null || !Path.IsPathFullyQualified(root) || game.Load is not { } save || !Path.IsPathFullyQualified(save)
            || !Path.IsPathFullyQualified(path) || Path.GetRelativePath(root, path) != FileName)
        {
            throw new ArgumentException("Benchmark remapping requires an isolated data directory and absolute stage paths.");
        }

        if (Path.GetRelativePath(root, save) != "input" || (File.GetAttributes(save) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("Expected a private input copy in the benchmark stage.");
    }

    /// <summary>
    /// Normal loads go straight to the reader. A private copy may need portable filenames before loading and synthetic bindings after.
    /// </summary>
    internal static SaveGame Load(GameOptions game, bool noGpu, string folder)
    {
        if (Environment.GetEnvironmentVariable(RemapVariable) is not { Length: > 0 } path) return SaveGame.Load(folder);
        if (!noGpu) throw new ArgumentException("Benchmark remapping requires --no-gpu.");

        CheckStage(game, path);
        BenchmarkSaveFiles.Prepare(folder, Path.GetDirectoryName(path)!);
        var save = SaveGame.Load(folder);
        Remap(save, path);

        return save;
    }

    /// <summary>
    /// Apply only to the initial load in memory. An invalid mapping must fail the run rather than quietly benchmarking new clans.
    /// </summary>
    static void Remap(SaveGame save, string path)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("MEITOU_BENCH_PLAYERS"), out int players)
            || players is < 1 or > HubSettings.MostDedicatedPlayers)
        {
            throw new ArgumentException("Invalid benchmark player count.");
        }

        if (!int.TryParse(Environment.GetEnvironmentVariable("MEITOU_BENCH_SEED") ?? "0", out int seed))
            throw new ArgumentException("Invalid benchmark seed.");

        var members = Members(save.Clans, seed);
        int mapped = Math.Min(players, members.Length);
        Console.WriteLine($"benchmap  available={members.Length} mapped={mapped} fresh={players - mapped}");
        if (mapped == 0) throw new ArgumentException("No saved clan members can control a living squad.");

        var names = Generate(path, players, members);
        SaveIdentities.Remap(save.Clans, save.Platoons, names);
    }

    /// <summary>
    /// Prefer recently active clans and members with a living character or owner role. Shuffle ties reproducibly in saved binding order.
    /// Only members who can command a living character will get a controllable squad in the bot's first snapshot.
    /// </summary>
    static string[] Members(SaveClans? save, int seed)
    {
        if (save is null) return [];

        var active = save.Clans.Where(c => !c.Dissolved)
            .ToDictionary(c => c.Id, c => c.LastOnlineUtc, StringComparer.Ordinal);
        var bound = save.Bindings.DistinctBy(b => b.PlayerId, StringComparer.Ordinal)
            .Where(b => active.ContainsKey(b.Faction))
            .ToArray();
        var platoons = save.Platoons.ToLookup(p => p.FactionId, StringComparer.Ordinal);
        var savedRoles = save.Roles.ToLookup(r => r.Faction, StringComparer.Ordinal);
        var eligible = new HashSet<string>(StringComparer.Ordinal);
        var preferred = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clan in bound.GroupBy(b => b.Faction, StringComparer.Ordinal))
        {
            var members = clan.Select(b => b.PlayerId).ToList();
            var roles = new FactionRoles();
            if (savedRoles[clan.Key].LastOrDefault() is { } saved) roles.Restore(saved.Owner, saved.Leaders);

            int squads = LivingSquads(save, platoons[clan.Key], roles, preferred);
            if (squads == 0) continue;

            Leadership.EnsureOwner(roles, members);
            if (roles.Owner is { } owner) preferred.Add(owner);

            foreach (string member in members)
            {
                if (member.Length == 0 || member.StartsWith('#')) continue;
                if (Enumerable.Range(0, squads).Any(id => roles.MayControl(id, member))) eligible.Add(member);
            }
        }

        var bindings = bound.Where(b => eligible.Contains(b.PlayerId)).ToArray();
        new Random(seed).Shuffle(bindings);

        return bindings.OrderByDescending(b => preferred.Contains(b.PlayerId))
            .ThenByDescending(b => active[b.Faction])
            .Select(b => b.PlayerId)
            .ToArray();
    }

    /// <summary>
    /// Number each visible living squad consecutively so its saved control list can be checked with the simulation's normal permissions.
    /// </summary>
    static int LivingSquads(SaveClans save, IEnumerable<SavePlatoon> platoons, FactionRoles roles, HashSet<string> preferred)
    {
        int count = 0;
        foreach (var platoon in platoons)
        {
            if (platoon.Name == SquadManagement.DeadSquadName || platoon.Record.Name == SquadManagement.DeadSquadName) continue;

            var squad = new Squad { Id = count, TemplateId = platoon.SquadTemplate };
            AutonomySave.Read(platoon.Record, squad);
            if (squad.Independent) continue;

            bool living = false;
            foreach (var character in platoon.Characters)
            {
                if (character.Medical?.Bools.GetValueOrDefault("dead") == true) continue;

                living = true;
                if (save.JoinedWith.TryGetValue(character.Handle, out string? member)) preferred.Add(member);
            }

            if (!living) continue;

            SquadControlSave.Read(platoon.Record, roles, count);
            count++;
        }

        return count;
    }

    #endregion

    #region One-use handoff

    /// <summary>
    /// Only the stage's temporary bundle is accepted, never a player's key file.
    /// </summary>
    const string FileName = "bench.keys";

    /// <summary>
    /// Format marker preceding the count and length-prefixed PKCS#8 keys in bot index order.
    /// </summary>
    static ReadOnlySpan<byte> Magic => "MBK1"u8;

    /// <summary>
    /// Limit each key before reading an externally supplied bundle.
    /// </summary>
    const int MaxKeyBytes = 1024;

    /// <summary>
    /// Imported keys owned by the swarm's host for the lifetime of the connections.
    /// </summary>
    readonly List<PlayerKey> _keys = [];

    /// <summary>
    /// One key per synthetic player, including players admitted to fresh clans.
    /// </summary>
    internal PlayerKey this[int index] => _keys[index];

    /// <summary>
    /// Export only newly created keys. The mapping from original player ids never leaves this process.
    /// </summary>
    static Dictionary<string, string> Generate(string path, int count, string[] members)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using var output = new BinaryWriter(new FileStream(path, options));
        output.Write(Magic);
        output.Write(count);

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            using var key = PlayerKey.Create();
            if (i < members.Length) names.Add(members[i], key.Identity);

            var bytes = key.Export();
            try
            {
                output.Write(bytes.Length);
                output.Write(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        return names;
    }

    /// <summary>
    /// Import the local or securely copied bundle before opening any connections. Destroy it as soon as the keys are in memory.
    /// </summary>
    internal static BenchmarkIdentities? ForBots(int count, string? path)
    {
        if (path is null) return null;
        if (!Path.IsPathFullyQualified(path) || Path.GetFileName(path) != FileName || count is < 1 or > HubSettings.MostDedicatedPlayers
            || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ArgumentException("Invalid benchmark key bundle path or player count.");
        }

        var keys = new BenchmarkIdentities();
        try
        {
            keys.Read(path, count);
            File.Delete(path);
            return keys;
        }
        catch
        {
            keys.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Check count, framing and key validity before consuming the file.
    /// </summary>
    void Read(string path, int count)
    {
        using var input = new BinaryReader(File.OpenRead(path));
        if (!input.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic) || input.ReadInt32() != count)
            throw new IOException("Unexpected benchmark key bundle.");

        for (int i = 0; i < count; i++)
        {
            int length = input.ReadInt32();
            if (length is < 1 or > MaxKeyBytes) throw new IOException("Invalid benchmark key length.");

            var bytes = input.ReadBytes(length);
            try
            {
                if (bytes.Length != length) throw new EndOfStreamException();
                _keys.Add(PlayerKey.Import(bytes));
            }
            catch (CryptographicException e)
            {
                throw new IOException("Invalid benchmark key.", e);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        if (input.BaseStream.Position != input.BaseStream.Length) throw new IOException("Trailing data in benchmark key bundle.");
    }

    /// <summary>
    /// The links borrow their keys. Release them after the swarm stops or after a failed import.
    /// </summary>
    public void Dispose()
    {
        foreach (var key in _keys) key.Dispose();
        _keys.Clear();
    }

    #endregion
}
