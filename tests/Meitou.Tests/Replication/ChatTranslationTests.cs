using System.Collections.Concurrent;
using Meitou.Game.Host;
using Meitou.Game.Host.Replica;
using Meitou.Game.Multiplayer;
using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;
using Meitou.Tests.Simulation;
using Meitou.Translation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Replication;

/// <summary>
/// The server's chat translation (docs/replication.md "Chat translation"): a line goes out as it was said, then once per reader language into the
/// readers who show translations; a sender who keeps their lines is never sent to the service; the daily budget and the channels hold it back.
/// </summary>
public sealed class ChatTranslationTests
{
    /// <summary>
    /// A translator that marks each text with its language and counts what it was asked.
    /// </summary>
    sealed class Marker(TranslatorKind kind = TranslatorKind.LibreTranslate) : IMachineTranslator
    {
        /// <summary>
        /// The texts asked for, with their language.
        /// </summary>
        public ConcurrentQueue<(string Html, string To)> Asked { get; } = new();

        /// <inheritdoc/>
        public TranslatorKind Kind => kind;

        /// <inheritdoc/>
        public Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from,
            CancellationToken cancel)
        {
            foreach (string text in html) Asked.Enqueue((text, to));
            return Task.FromResult<IReadOnlyList<MachineTranslated?>>([.. html.Select(t => new MachineTranslated($"[{to}] {t}", "en"))]);
        }
    }

    [Fact]
    public void Line_numbers_choices_and_translations_cross_the_wire()
    {
        using var writer = new WireWriter();
        var reader = new WireReader();
        HubProtocol.WriteChatLine(writer, new ChatLine(ChatChannel.Global, "Alice", "0123456789abcdef", "hello") { Id = 70000 });
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ServerMessage.Chat, reader.ReadByte());
        Assert.Equal(70000u, HubProtocol.ReadChatLine(reader).Id);

        writer.Reset();
        HubProtocol.WriteChatTranslation(writer, "pt_BR", ChatTranslationChoice.ShowTranslations);
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ClientMessage.ChatTranslation, reader.ReadByte());
        Assert.Equal(("pt_BR", ChatTranslationChoice.ShowTranslations), HubProtocol.ReadChatTranslation(reader));

        writer.Reset();
        HubProtocol.WriteChatTranslation(writer, "x\"<y", ChatTranslationChoice.Both);
        reader.Reset(writer.Written.ToArray());
        reader.ReadByte();
        Assert.Equal("", HubProtocol.ReadChatTranslation(reader).Language);

        writer.Reset();
        HubProtocol.WriteChatTranslated(writer, 7, "hallo", TranslatorKind.Google);
        reader.Reset(writer.Written.ToArray());
        Assert.Equal((byte)ServerMessage.ChatTranslated, reader.ReadByte());
        Assert.Equal((7u, "hallo", TranslatorKind.Google), HubProtocol.ReadChatTranslated(reader));
    }

    [Fact]
    public void A_line_is_translated_once_per_reader_language_for_the_readers_who_show_translations()
    {
        var translator = new Marker();
        using var party = Party.Start(new HubSettings { ChatTranslator = translator, ChatRefill = TimeSpan.FromHours(1) },
            ("Alice", "en_GB", ChatTranslationChoice.Both), ("Bob", "de_DE", ChatTranslationChoice.Both),
            ("Carol", "de_DE", ChatTranslationChoice.Both), ("Dave", "fr_FR", ChatTranslationChoice.TranslateMine),
            ("Erin", "en_US", ChatTranslationChoice.Both));

        HubJoin.SendChat(party.Connection("Alice"), ChatChannel.Global, "hello @Bob, see https://example.com/x");
        party.PumpUntil(() => party.Answers("Bob").Translations.Count > 0 && party.Answers("Carol").Translations.Count > 0);
        party.PumpFrames(5);

        var (html, to) = Assert.Single(translator.Asked);
        Assert.Equal("de_DE", to);
        Assert.DoesNotContain("@Bob", html);
        Assert.DoesNotContain("example.com", html);
        foreach (string name in new[] { "Bob", "Carol" })
        {
            var line = Assert.Single(party.Answers(name).Chats);
            var translated = Assert.Single(party.Answers(name).Translations);
            Assert.NotEqual(0u, line.Id);
            Assert.Equal(line.Id, translated.Id);
            Assert.Equal("[de_DE] hello @Bob, see https://example.com/x", translated.Text);
            Assert.Equal(TranslatorKind.LibreTranslate, translated.By);
        }

        Assert.Empty(party.Answers("Alice").Translations);
        Assert.Empty(party.Answers("Dave").Translations);
        Assert.Empty(party.Answers("Erin").Translations);
        Assert.Equal(HubStats.CodePoints("hello @Bob, see https://example.com/x"), party.Hub.Stats.ChatTranslatedCharacters);
    }

    [Fact]
    public void A_sender_who_keeps_their_lines_is_never_sent_to_the_service()
    {
        var translator = new Marker();
        using var party = Party.Start(new HubSettings { ChatTranslator = translator },
            ("Alice", "en_GB", ChatTranslationChoice.ShowTranslations), ("Bob", "de_DE", ChatTranslationChoice.Both));

        HubJoin.SendChat(party.Connection("Alice"), ChatChannel.Global, "my secret plan");
        party.PumpUntil(() => party.Answers("Bob").Chats.Count > 0);
        party.PumpFrames(10);

        Assert.Empty(translator.Asked);
        Assert.Empty(party.Answers("Bob").Translations);
    }

    /// <summary>
    /// Every line carries whether its sender allows translation, on the wire and from the hub, whether or not the server translates: a reader's
    /// own service goes by it.
    /// </summary>
    [Fact]
    public void Each_line_says_whether_its_sender_allows_translation()
    {
        using var writer = new WireWriter();
        var reader = new WireReader();
        HubProtocol.WriteChatLine(writer, new ChatLine(ChatChannel.Global, "Alice", "0123456789abcdef", "hello") { MayTranslate = true, IsAdmin = true });
        reader.Reset(writer.Written.ToArray());
        reader.ReadByte();
        var read = HubProtocol.ReadChatLine(reader);
        Assert.True(read.MayTranslate);
        Assert.True(read.IsAdmin);

        using var party = Party.Start(new HubSettings(), ("Alice", "en_GB", ChatTranslationChoice.Both),
            ("Bob", "de_DE", ChatTranslationChoice.ShowTranslations), ("Carol", "fr_FR", ChatTranslationChoice.Both));
        HubJoin.SendChat(party.Connection("Alice"), ChatChannel.Global, "hello");
        HubJoin.SendChat(party.Connection("Bob"), ChatChannel.Global, "hallo");
        party.PumpUntil(() => party.Answers("Carol").Chats.Count >= 2);

        Assert.True(party.Answers("Carol").Chats.Single(l => l.Sender == "Alice").MayTranslate);
        Assert.False(party.Answers("Carol").Chats.Single(l => l.Sender == "Bob").MayTranslate);
    }

    /// <summary>
    /// A player's own service translates only other players' lines whose senders allow it, while the player shows translations; and the server is
    /// then told not to translate for them, so it spends nothing on their reading.
    /// </summary>
    [Fact]
    public void A_players_own_service_goes_by_the_senders_choice_and_relieves_the_server()
    {
        var line = new ChatLine(ChatChannel.Global, "Alice", "0123456789abcdef", "hello") { MayTranslate = true };
        var other = ChatLog.Delivered(line, []);
        var own = ChatLog.Delivered(line, [], "Alice", own: true);
        var server = ChatLog.Delivered(new ChatLine(ChatChannel.Global, "srv", "", "restart soon") { MayTranslate = true }, []);
        var config = new UserConfig { ChatShowTranslations = true, ChatTranslateMine = true, MachineTranslation = "libretranslate" };
        try
        {
            MachineTranslationSetup.Apply(config);
            Assert.True(ChatLog.OwnTranslates(other, line));
            Assert.False(ChatLog.OwnTranslates(other, line with { MayTranslate = false }));
            Assert.False(ChatLog.OwnTranslates(own, line));
            Assert.False(ChatLog.OwnTranslates(server, line));
            Assert.Equal(ChatTranslationChoice.TranslateMine, ChatTranslationChoices.Sent);

            config.ChatShowTranslations = false;
            ChatTranslationChoices.Use(config);
            Assert.False(ChatLog.OwnTranslates(other, line));

            config.ChatShowTranslations = true;
            config.MachineTranslation = "off";
            MachineTranslationSetup.Apply(config);
            Assert.Equal(ChatTranslationChoice.Both, ChatTranslationChoices.Sent);
        }
        finally
        {
            MachineTranslationSetup.Apply(new UserConfig());
        }
    }

    /// <summary>
    /// A service of the player's own that could not start (Google without a key) leaves the server's translations on, so the player is not left
    /// with none.
    /// </summary>
    [Fact]
    public void An_own_service_that_cannot_start_leaves_the_servers_translations_on()
    {
        var config = new UserConfig { ChatShowTranslations = true, ChatTranslateMine = true, MachineTranslation = "google" };
        try
        {
            MachineTranslationSetup.Apply(config);
            Assert.Null(MachineTranslationSetup.Chat);
            Assert.NotEqual("", MachineTranslationSetup.Problem);
            Assert.False(ChatTranslationChoices.OwnService);
            Assert.Equal(ChatTranslationChoice.Both, ChatTranslationChoices.Sent);
        }
        finally
        {
            MachineTranslationSetup.Apply(new UserConfig());
        }
    }

    /// <summary>
    /// A failure under the limit says which translation failed, how many times of how many and why; the one that reaches the limit says it
    /// stopped and until when.
    /// </summary>
    [Fact]
    public void A_failure_says_how_many_and_the_last_one_says_it_stopped()
    {
        string second = MachineTranslationSetup.FailureNotice(MachineTranslationSetup.TranslationPart.Chat, 2, "401 Unauthorized");
        Assert.Contains("(2 of 6)", second);
        Assert.Contains("401 Unauthorized", second);
        Assert.StartsWith("Chat", second);
        Assert.StartsWith("Game text", MachineTranslationSetup.FailureNotice(MachineTranslationSetup.TranslationPart.GameText, 1, "timeout"));

        string last = MachineTranslationSetup.FailureNotice(MachineTranslationSetup.TranslationPart.Chat, MachineTranslators.MaxFailures, "bad key");
        Assert.Contains("stopped after 6 failures in a row", last);
        Assert.Contains("won't try again until you change a translation setting or restart the game", last);
        Assert.Contains("bad key", last);
    }

    /// <summary>
    /// A service that keeps failing reports each failure for the screen; once it gave up the settings say so in red until a setting changes,
    /// which starts it afresh and drops what the old one reported.
    /// </summary>
    [Fact]
    public async Task A_service_that_keeps_failing_is_reported_and_stops_until_its_settings_change()
    {
        var config = new UserConfig { ChatShowTranslations = true, MachineTranslation = "libretranslate", MachineTranslationUrl = "http://127.0.0.1:1" };
        try
        {
            MachineTranslationSetup.Apply(config);
            var chat = MachineTranslationSetup.Chat!;
            Assert.Equal("", MachineTranslationSetup.StoppedNote());
            for (int i = 0; i < MachineTranslators.MaxFailures; i++) await chat.Offer(i, "line " + i);

            var notices = MachineTranslationSetup.TakeFailureNotices();
            Assert.Equal(MachineTranslators.MaxFailures, notices.Count);
            Assert.Contains("(1 of 6)", notices[0]);
            Assert.Contains("stopped after 6 failures in a row", notices[^1]);
            Assert.Empty(MachineTranslationSetup.TakeFailureNotices());
            Assert.Contains("Chat translation stopped", MachineTranslationSetup.StoppedNote());
            Assert.False(ChatTranslationChoices.OwnService);

            MachineTranslationSetup.Apply(config);
            Assert.Equal("", MachineTranslationSetup.StoppedNote());
            Assert.True(ChatTranslationChoices.OwnService);
        }
        finally
        {
            MachineTranslationSetup.Apply(new UserConfig());
        }
    }

    /// <summary>
    /// A service missing its key is said in red, as a translation that stopped is.
    /// </summary>
    [Fact]
    public void A_service_missing_its_key_is_said_in_red()
    {
        try
        {
            MachineTranslationSetup.Apply(new UserConfig { MachineTranslation = "azure" });
            Assert.Equal("This service needs a key.", MachineTranslationSetup.StoppedNote());
        }
        finally
        {
            MachineTranslationSetup.Apply(new UserConfig());
        }
    }

    /// <summary>
    /// The setup guide opens the wiki's page in the player's language where the wiki has one, else the English page.
    /// </summary>
    [Theory]
    [InlineData("ru_RU", "https://kenshiwiki.com/ru/meitouclient/translation")]
    [InlineData("zh_CN", "https://kenshiwiki.com/zh/meitouclient/translation")]
    [InlineData("de_DE", "https://kenshiwiki.com/meitouclient/translation")]
    [InlineData("", "https://kenshiwiki.com/meitouclient/translation")]
    public void The_setup_guide_opens_the_wiki_page_in_the_players_language(string code, string url) =>
        Assert.Equal(url, MachineTranslationSetup.GuideUrl(code));

    [Theory]
    [InlineData(5, ChatChannel.Global, "hi", 1)]
    [InlineData(5, ChatChannel.Global, "hello world", 0)]
    [InlineData(0, ChatChannel.Global, "hello world", 1)]
    [InlineData(5, ChatChannel.Local, "hi", 0)]
    public void The_daily_budget_and_the_channels_hold_translation_back(long dailyChars, ChatChannel translated, string text, int asked)
    {
        var translator = new Marker();
        var settings = new HubSettings
        {
            ChatTranslator = translator,
            ChatTranslationDailyChars = dailyChars,
            ChatTranslationChannels = new HashSet<ChatChannel> { translated },
        };
        using var party = Party.Start(settings, ("Alice", "en_GB", ChatTranslationChoice.Both), ("Bob", "de_DE", ChatTranslationChoice.Both));

        HubJoin.SendChat(party.Connection("Alice"), ChatChannel.Global, text);
        party.PumpUntil(() => party.Answers("Bob").Chats.Count > 0 && party.Answers("Bob").Translations.Count >= asked);
        party.PumpFrames(10);

        Assert.Equal(asked, translator.Asked.Count);
        Assert.Equal(asked, party.Answers("Bob").Translations.Count);
        Assert.Equal(asked * HubStats.CodePoints(text), party.Hub.Stats.ChatTranslatedCharacters);
    }

    [Fact]
    public void The_roster_says_whether_the_server_translates_and_whether_by_Google()
    {
        Assert.Equal(ChatServerFlags.None, HubChatTranslation.FlagsOf(new HubSettings()));
        Assert.Equal(ChatServerFlags.Translation, HubChatTranslation.FlagsOf(new HubSettings { ChatTranslator = new Marker() }));
        Assert.Equal(ChatServerFlags.Translation | ChatServerFlags.TranslationByGoogle,
            HubChatTranslation.FlagsOf(new HubSettings { ChatTranslator = new Marker(TranslatorKind.Google) }));
    }

    [Fact]
    public void A_translated_line_keeps_its_original_and_a_shout_stays_a_shout()
    {
        var entry = new ChatEntry(ChatChannel.Global, "Alice", "", "HELLO", 0) { IsShout = true };
        var translated = ChatLog.Translated(entry, new ChatTranslatedLine(1, "#hallo", TranslatorKind.Google), "Bob", ["Alice", "Bob"]);
        Assert.Equal("HALLO", translated.Text);
        Assert.Equal("HELLO", translated.Original);
        Assert.Equal(TranslatorKind.Google, translated.TranslatedBy);
        Assert.Equal("Alice (translated): ", ChatInk.NameLabel(translated));
        Assert.Equal("Alice: ", ChatInk.NameLabel(entry));
    }

    [Fact]
    public void Server_options_read_the_service_its_limits_and_its_key_from_the_file_only()
    {
        Assert.Equal(TranslatorKind.Google, GameOptions.ParseChatTranslation("google"));
        Assert.Equal(TranslatorKind.Off, GameOptions.ParseChatTranslation("off"));
        Assert.Throws<ArgumentException>(() => GameOptions.ParseChatTranslation("deepl"));
        Assert.Throws<ArgumentException>(() => GameOptions.ParseChatTranslationUrl("ftp://x"));
        Assert.Throws<ArgumentException>(() => GameOptions.ParseChatTranslationDailyChars("-1"));
        Assert.Equal(new HashSet<ChatChannel> { ChatChannel.Global, ChatChannel.Faction },
            GameOptions.ParseChatTranslationChannels("global, Faction"));
        Assert.Throws<ArgumentException>(() => GameOptions.ParseChatTranslationChannels("global,1"));

        string file = Path.Combine(Path.GetTempPath(), $"meitou-chat-translation-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """{ "chatTranslation": "azure", "chatTranslationRegion": "westeurope", "chatTranslationKey": "k3y" }""");
            string[] args = ServerConfigFile.PrependFromFile(file, ["--server"], out var secrets);
            Assert.Equal(["--chat-translation", "azure", "--chat-translation-region", "westeurope", "--server"], args);
            Assert.DoesNotContain("k3y", args);
            Assert.Equal("k3y", secrets.ChatTranslationKey);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// Players joined to a hub, each having told it their language and choice.
    /// </summary>
    sealed class Party : IDisposable
    {
        /// <summary>
        /// How long <see cref="PumpUntil"/> waits: translations come back on the thread pool, which a busy test run can hold up for a while.
        /// </summary>
        static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The world the hub runs on.
        /// </summary>
        readonly SimWorld _world;

        /// <summary>
        /// The loopback the players connect through.
        /// </summary>
        readonly LoopbackListener _listener = new();

        /// <summary>
        /// The players' keys, connections and answers, by name.
        /// </summary>
        readonly Dictionary<string, (PlayerKey Key, LoopbackConnection Connection, HubJoin.Answers Answers)> _players = [];

        /// <summary>
        /// The hub.
        /// </summary>
        public ReplicationHub Hub { get; }

        /// <summary>
        /// A hub of <paramref name="settings"/> on a started town.
        /// </summary>
        Party(HubSettings settings)
        {
            (_world, _, _, _) = ServerTown.Started(ServerScaling.Default);
            Hub = new ReplicationHub(_listener, settings);
        }

        /// <summary>
        /// A hub of <paramref name="settings"/> with <paramref name="players"/> joined and their choices taken.
        /// </summary>
        public static Party Start(HubSettings settings, params (string Name, string Language, ChatTranslationChoice Choice)[] players)
        {
            var party = new Party(settings);
            foreach (var (name, language, choice) in players)
            {
                var key = PlayerKey.Create();
                var (connection, answers) = ModerationTests.Join(party._world, party.Hub, party._listener, name, key);
                party._players[name] = (key, connection, answers);
                HubJoin.SendChatTranslation(connection, language, choice);
            }
            party.PumpFrames(3);
            return party;
        }

        /// <summary>
        /// <paramref name="name"/>'s connection.
        /// </summary>
        public LoopbackConnection Connection(string name) => _players[name].Connection;

        /// <summary>
        /// What <paramref name="name"/> has received.
        /// </summary>
        public HubJoin.Answers Answers(string name) => _players[name].Answers;

        /// <summary>
        /// Runs the hub, taking every player's messages, until <paramref name="done"/>.
        /// </summary>
        public void PumpUntil(Func<bool> done)
        {
            var deadline = DateTime.UtcNow + Patience;
            while (DateTime.UtcNow < deadline)
            {
                PumpFrames(1);
                if (done()) return;
            }

            Assert.Fail($"nothing came in {Patience.TotalSeconds} s");
        }

        /// <summary>
        /// Runs the hub <paramref name="frames"/> frames, taking every player's messages.
        /// </summary>
        public void PumpFrames(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                _world.RunTicks(1);
                Hub.Frame(_world);
                Thread.Sleep(2);
                TakeAll();
            }
        }

        /// <summary>
        /// Takes what every player has received.
        /// </summary>
        void TakeAll()
        {
            foreach (var (key, connection, answers) in _players.Values) HubJoin.Take(connection, answers, key);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Hub.Dispose();
            _listener.Dispose();
            foreach (var player in _players.Values) player.Key.Dispose();
            _world.Dispose();
        }
    }
}
