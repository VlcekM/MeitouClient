using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meitou.Content;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// A persistent custom chat channel record (docs/replication.md "Chat").
/// </summary>
sealed class SavedChatChannel
{
    public ushort Id { get; set; }
    public string Name { get; set; } = "";
    public bool AdminChannel { get; set; }
    public string OwnerId { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public bool DefaultJoined { get; set; }
    public bool AllowOptOut { get; set; } = true;
    public bool InviteOnly { get; set; }
    public string PasswordSalt { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public List<string> Members { get; set; } = [];
    public List<string> OptedOut { get; set; } = [];
    public List<string> Invited { get; set; } = [];
    public List<string> Kicked { get; set; } = [];
}

/// <summary>
/// Runtime state for one custom chat channel, backed by <see cref="ChatChannelsFile"/> with O(1) identity sets for message delivery.
/// </summary>
sealed class ChatChannelState
{
    public ushort Id { get; }
    public string Name { get; }
    public bool AdminChannel { get; }
    public string OwnerId { get; }
    public string OwnerName { get; }
    public bool DefaultJoined { get; set; }
    public bool AllowOptOut { get; set; }
    public bool InviteOnly { get; set; }
    public string PasswordSalt { get; private set; } = "";
    public string PasswordHash { get; private set; } = "";
    public HashSet<string> Members { get; } = new(StringComparer.Ordinal);
    public HashSet<string> OptedOut { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Invited { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Kicked { get; } = new(StringComparer.Ordinal);

    public bool HasPassword => PasswordHash.Length > 0 && PasswordSalt.Length > 0;

    public ChatChannelState(ushort id, string name, bool adminChannel, string ownerId, string ownerName)
    {
        Id = id;
        Name = name;
        AdminChannel = adminChannel;
        OwnerId = ownerId;
        OwnerName = ownerName;
        AllowOptOut = true;
    }

    public static ChatChannelState FromSaved(SavedChatChannel saved)
    {
        var state = new ChatChannelState(saved.Id, saved.Name, saved.AdminChannel, saved.OwnerId ?? "", saved.OwnerName ?? "")
        {
            DefaultJoined = saved.DefaultJoined,
            AllowOptOut = saved.AllowOptOut,
            InviteOnly = saved.InviteOnly,
            PasswordSalt = saved.PasswordSalt ?? "",
            PasswordHash = saved.PasswordHash ?? "",
        };
        foreach (string id in saved.Members ?? []) state.Members.Add(id);
        foreach (string id in saved.OptedOut ?? []) state.OptedOut.Add(id);
        foreach (string id in saved.Invited ?? []) state.Invited.Add(id);
        foreach (string id in saved.Kicked ?? []) state.Kicked.Add(id);
        return state;
    }

    public SavedChatChannel ToSaved() => new()
    {
        Id = Id,
        Name = Name,
        AdminChannel = AdminChannel,
        OwnerId = OwnerId,
        OwnerName = OwnerName,
        DefaultJoined = DefaultJoined,
        AllowOptOut = AllowOptOut,
        InviteOnly = InviteOnly,
        PasswordSalt = PasswordSalt,
        PasswordHash = PasswordHash,
        Members = [.. Members.Order(StringComparer.Ordinal)],
        OptedOut = [.. OptedOut.Order(StringComparer.Ordinal)],
        Invited = [.. Invited.Order(StringComparer.Ordinal)],
        Kicked = [.. Kicked.Order(StringComparer.Ordinal)],
    };

    /// <summary>
    /// The one way to check whether <paramref name="identity"/> belongs to this channel (explicit membership or an un-kicked, un-opted-out,
    /// non-pending-invite default member). Non-managers cannot add themselves to <see cref="OptedOut"/> when <see cref="AllowOptOut"/> is false;
    /// turning <see cref="AllowOptOut"/> off clears <see cref="OptedOut"/> so everyone rejoins while still letting managers leave afterwards.
    /// </summary>
    public bool IsMember(string identity) =>
        Members.Contains(identity)
        || (DefaultJoined && !Kicked.Contains(identity) && !OptedOut.Contains(identity) && !Invited.Contains(identity));

    public void SetPassword(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            PasswordSalt = "";
            PasswordHash = "";
            return;
        }

        byte[] salt = RandomNumberGenerator.GetBytes(16);
        PasswordSalt = Convert.ToBase64String(salt);
        PasswordHash = Convert.ToBase64String(HashPassword(salt, password));
    }

    public void RestorePassword(string salt, string hash)
    {
        PasswordSalt = salt;
        PasswordHash = hash;
    }

    public bool CheckPassword(string password)
    {
        if (!HasPassword || string.IsNullOrEmpty(password)) return false;

        try
        {
            byte[] salt = Convert.FromBase64String(PasswordSalt);
            byte[] expected = Convert.FromBase64String(PasswordHash);
            byte[] actual = HashPassword(salt, password);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    static byte[] HashPassword(byte[] salt, string password)
    {
        byte[] pwBytes = Encoding.UTF8.GetBytes(password);
        byte[] combined = new byte[salt.Length + pwBytes.Length];
        salt.CopyTo(combined, 0);
        pwBytes.CopyTo(combined, salt.Length);
        return SHA256.HashData(combined);
    }
}

/// <summary>
/// Persistent storage for custom chat channels and Global chat opt-outs (docs/replication.md "Chat"). Loaded once at hub start and explicitly
/// on operator reload so chat message delivery never touches disk. Writes atomically only on mutations; refuses to overwrite an unreadable file.
/// </summary>
sealed class ChatChannelsFile
{
    internal sealed class Content
    {
        public ushort NextId { get; set; } = 1;
        public bool? AllowPlayerChannels { get; set; }
        public bool? AllowGlobalOptOut { get; set; }
        public List<string> GlobalOptedOut { get; set; } = [];
        public List<SavedChatChannel> Channels { get; set; } = [];
    }

    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Dedicated storage, absent for standalone JSON files.
    /// </summary>
    readonly IServerStore? _store;

    readonly string? _path;
    ushort _nextId = 1;
    bool _unreadable;

    public bool? AllowPlayerChannels { get; set; }
    public bool? AllowGlobalOptOut { get; set; }
    public HashSet<string> GlobalOptedOut { get; } = new(StringComparer.Ordinal);
    public List<ChatChannelState> Channels { get; } = [];
    public Dictionary<ushort, ChatChannelState> ById { get; } = [];
    public Dictionary<string, ChatChannelState> ByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Unreadable => _unreadable;

    public ChatChannelsFile(string? path, IServerStore? store = null)
    {
        _store = store;
        _path = path;
        Reload();
    }

    public bool Reload()
    {
        if (_path is null) return true;
        if (_store is null && !File.Exists(_path))
        {
            Clear();
            _unreadable = false;
            return true;
        }

        try
        {
            var read = _store?.Channels() ?? JsonSerializer.Deserialize<Content>(File.ReadAllText(_path), Options)
                ?? throw new JsonException("the file is empty");
            Clear();
            _nextId = read.NextId == 0 ? (ushort)1 : read.NextId;
            AllowPlayerChannels = read.AllowPlayerChannels;
            AllowGlobalOptOut = read.AllowGlobalOptOut;
            foreach (string id in read.GlobalOptedOut ?? []) GlobalOptedOut.Add(id);

            foreach (var saved in read.Channels ?? [])
            {
                if (saved is null || saved.Id == 0 || Channels.Count >= HubProtocol.MaxCustomChannels) continue;
                if (!HubChatChannels.TryNormalizeName(saved.Name ?? "", out string normalized))
                {
                    Console.Error.WriteLine($"chat      skipping invalid channel name in {_path}: {saved.Name}");
                    continue;
                }

                if (ById.ContainsKey(saved.Id) || ByName.ContainsKey(normalized)) continue;

                saved.Name = normalized;
                var state = ChatChannelState.FromSaved(saved);
                AddInMemory(state);
                if (saved.Id >= _nextId && saved.Id < ushort.MaxValue) _nextId = (ushort)(saved.Id + 1);
            }

            _unreadable = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"chat      the channels file {_path} cannot be read: {e.Message}");
            _unreadable = true;
            return false;
        }
    }

    public ushort AllocateId()
    {
        for (int tries = 0; tries < ushort.MaxValue; tries++)
        {
            ushort candidate = _nextId == 0 ? (ushort)1 : _nextId;
            _nextId = candidate == ushort.MaxValue ? (ushort)1 : (ushort)(candidate + 1);
            if (!ById.ContainsKey(candidate)) return candidate;
        }

        return 0;
    }

    public void AddInMemory(ChatChannelState state)
    {
        Channels.Add(state);
        ById[state.Id] = state;
        ByName[state.Name] = state;
    }

    public void RemoveInMemory(ChatChannelState state)
    {
        Channels.Remove(state);
        ById.Remove(state.Id);
        ByName.Remove(state.Name);
    }

    public bool Save()
    {
        if (_unreadable) return false;
        if (_path is null) return true;

        var content = new Content
        {
            NextId = _nextId,
            AllowPlayerChannels = AllowPlayerChannels,
            AllowGlobalOptOut = AllowGlobalOptOut,
            GlobalOptedOut = [.. GlobalOptedOut.Order(StringComparer.Ordinal)],
            Channels = [.. Channels.Select(static c => c.ToSaved())],
        };
        try
        {
            if (_store is not null)
            {
                _store.SaveChannels(content);
                return true;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(content, Options));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"chat      the channels file {_path} cannot be written: {e.Message}");
            return false;
        }
    }

    void Clear()
    {
        _nextId = 1;
        AllowPlayerChannels = null;
        AllowGlobalOptOut = null;
        GlobalOptedOut.Clear();
        Channels.Clear();
        ById.Clear();
        ByName.Clear();
    }
}
