using System.Text.RegularExpressions;
using Meitou.Localisation;
using Meitou.Translation;

namespace Meitou.Tests.Translation;

/// <summary>
/// Runs the classes that set <see cref="ShownText.Machine"/> alone: it is one pass for the process, and every other test's shown text would go
/// through it.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ShownTextCollection
{
    /// <summary>
    /// The collection's name.
    /// </summary>
    public const string Name = "ShownText";
}

/// <summary>
/// The shield that keeps tokens out of a translator's hands (<see cref="TranslationShield"/>), and the machine translation of shown text
/// (<see cref="ShownTranslation"/>): which texts it sends, that a text shows as it is until its translation is back, what it keeps.
/// </summary>
[Collection(ShownTextCollection.Name)]
public sealed partial class ShownTranslationTests : IDisposable
{
    /// <summary>
    /// A fake service: upper-cases the text outside tags, says it detected <see cref="Detected"/>, and counts the texts it got.
    /// </summary>
    sealed partial class Shouter : IMachineTranslator
    {
        /// <summary>
        /// The language it says it detected.
        /// </summary>
        public string Detected { get; set; } = "en";

        /// <summary>
        /// The texts it was sent.
        /// </summary>
        public List<string> Sent { get; } = [];

        /// <summary>
        /// Whether it refuses.
        /// </summary>
        public bool Refuses { get; set; }

        /// <inheritdoc/>
        public TranslatorKind Kind => TranslatorKind.LibreTranslate;

        /// <inheritdoc/>
        public Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from, CancellationToken cancel)
        {
            if (Refuses) throw new MachineTranslationException("refused");

            Sent.AddRange(html);
            IReadOnlyList<MachineTranslated?> answers = [.. html.Select(h => new MachineTranslated(Shout(h), Detected))];
            return Task.FromResult(answers);
        }

        /// <summary>
        /// <paramref name="html"/> with its text, not its tags, upper-cased.
        /// </summary>
        static string Shout(string html) => Text().Replace(html, m => m.Value.ToUpperInvariant());

        /// <summary>
        /// Text between tags.
        /// </summary>
        [GeneratedRegex("(?<=^|>)[^<]+")]
        private static partial Regex Text();
    }

    /// <summary>
    /// The file translations are kept in.
    /// </summary>
    readonly string _file = Path.Combine(Path.GetTempPath(), $"meitou-shown-{Guid.NewGuid():N}.jsonl");

    /// <summary>
    /// The file the day's count is kept in.
    /// </summary>
    readonly string _usage = Path.Combine(Path.GetTempPath(), $"meitou-usage-{Guid.NewGuid():N}.json");

    /// <summary>
    /// The pass under test, removed after each test.
    /// </summary>
    ShownTranslation? _running;

    /// <inheritdoc/>
    public void Dispose()
    {
        _running?.Dispose();
        ShownText.Machine = null;
        File.Delete(_file);
        File.Delete(_usage);
    }

    /// <summary>
    /// Starts translating into German through <paramref name="translator"/>, without a worker (the test sends), within
    /// <paramref name="allowance"/> (null: no limit).
    /// </summary>
    ShownTranslation Start(IMachineTranslator translator, TranslationAllowance? allowance = null)
    {
        _running?.Dispose();
        _running = new ShownTranslation(translator, "de_DE", _file, allowance);
        _running.Start(worker: false);
        return _running;
    }

    /// <summary>
    /// Tokens, placeholders, colour codes and line breaks come back as they were; the rest is translated, entities decoded, white space kept.
    /// </summary>
    [Fact]
    public void The_shield_keeps_tokens_and_restores_the_rest()
    {
        var shield = new TranslationShield("  Hi /YOURNAME/, take {1} & go\nnow #ff8800red\\n ", TranslationShield.GameTokens());

        Assert.DoesNotContain("/YOURNAME/", shield.Html, StringComparison.Ordinal);
        Assert.Contains("&amp;", shield.Html, StringComparison.Ordinal);
        Assert.Contains("<br>", shield.Html, StringComparison.Ordinal);
        string? back = shield.Restore(shield.Html.Replace("Hi", "Hallo", StringComparison.Ordinal).Replace("<br>", "<BR/>", StringComparison.Ordinal));
        Assert.Equal("  Hallo /YOURNAME/, take {1} & go\nnow #ff8800red\\n ", back);
    }

    /// <summary>
    /// An answer that lost or doubled a marker, or holds a tag of its own, is not shown.
    /// </summary>
    [Fact]
    public void A_broken_answer_is_not_restored()
    {
        var shield = new TranslationShield("Give {1} to {2}", TranslationShield.GameTokens());

        Assert.Null(shield.Restore("Gib <x i=\"0\"/> an"));
        Assert.Null(shield.Restore("Gib <x i=\"0\"/> an <x i=\"0\"/>"));
        Assert.Null(shield.Restore("Gib <x i=\"0\"></x> an <x i=\"1\"/> <script>x</script>"));
        Assert.Equal("Gib {1} an {2}", shield.Restore("Gib <x i='0'></x> an <X i=\"1\" />"));
        Assert.False(new TranslationShield(" {1} - 25% ", TranslationShield.GameTokens()).HasWords);
    }

    /// <summary>
    /// A record's text and a message no catalog translated show as they are until sent, then translated, their tokens kept; the answers are
    /// refreshed so the translation shows.
    /// </summary>
    [Fact]
    public async Task Texts_show_as_they_are_until_their_translation_is_back()
    {
        var shouter = new Shouter();
        var running = Start(shouter);
        int revision = ShownText.Revision;

        Assert.Equal("A rusty blade", ShownText.Record("item1", "A rusty blade", "description"));
        Assert.Equal("Give {1} cats", ShownText.Of(ShownTextKind.Message, "Give {1} cats", "Give {1} cats"));
        Assert.Equal("Hello /YOURNAME/", ShownText.Line("line1", "Hello /YOURNAME/", null));
        Assert.Equal(3, await running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
        ShownText.Refresh();

        Assert.True(ShownText.Revision > revision);
        Assert.Equal("A RUSTY BLADE", ShownText.Record("item1", "A rusty blade", "description"));
        Assert.Equal("GIVE {1} CATS", ShownText.Of(ShownTextKind.Message, "Give {1} cats", "Give {1} cats"));
        Assert.Equal("HELLO /YOURNAME/", ShownText.Line("line1", "Hello /YOURNAME/", null));
    }

    /// <summary>
    /// A message a catalog translated, a name of its own and a text a mod's source changed are never sent.
    /// </summary>
    [Fact]
    public async Task Translated_texts_and_names_are_left_alone()
    {
        var shouter = new Shouter();
        var running = Start(shouter);
        var host = new object();
        ShownText.Add(host, "test", c => c.Key == "renamed" ? "Umbenannt" : null);
        try
        {
            ShownText.Of(ShownTextKind.Message, "Inventory", "Inventar");
            ShownText.Name("character", "", "", "Beep");
            ShownText.Record("renamed", "Renamed");
            await running.TranslateQueuedAsync(TestContext.Current.CancellationToken);

            Assert.Empty(shouter.Sent);
        }
        finally
        {
            ShownText.Remove(host);
        }
    }

    /// <summary>
    /// A text the service finds already in the language, or that has no words, stays as it is and is not sent again.
    /// </summary>
    [Fact]
    public async Task Texts_already_in_the_language_stay_as_they_are()
    {
        var shouter = new Shouter { Detected = "de" };
        var running = Start(shouter);

        ShownText.Record("item1", "Ein Schwert", "description");
        ShownText.Record("item2", "{1} %", "description");
        await running.TranslateQueuedAsync(TestContext.Current.CancellationToken);
        ShownText.Refresh();

        Assert.Equal("Ein Schwert", ShownText.Record("item1", "Ein Schwert", "description"));
        Assert.Single(shouter.Sent);
        Assert.Equal(0, await running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Translations are kept in the file: a new start shows them at once without sending anything.
    /// </summary>
    [Fact]
    public async Task Kept_translations_are_shown_after_a_restart()
    {
        var running = Start(new Shouter());
        ShownText.Record("item1", "A rusty blade", "description");
        await running.TranslateQueuedAsync(TestContext.Current.CancellationToken);

        var again = new Shouter();
        Start(again);

        Assert.Equal("A RUSTY BLADE", ShownText.Record("item1", "A rusty blade", "description"));
        Assert.Empty(again.Sent);
    }

    /// <summary>
    /// A refusal puts the texts back to be sent again and says why; stopping removes the pass, so texts show as the game has them.
    /// </summary>
    [Fact]
    public async Task A_refusal_keeps_the_texts_and_stopping_removes_the_pass()
    {
        var shouter = new Shouter { Refuses = true };
        var running = Start(shouter);
        List<(int, string)> failed = [];
        running.Failed += (failures, error) => failed.Add((failures, error));
        ShownText.Record("item1", "A rusty blade", "description");

        await Assert.ThrowsAsync<MachineTranslationException>(() => running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, running.Failures);
        Assert.Equal("refused", running.LastError);
        Assert.Equal([(1, "refused")], failed);
        Assert.False(running.Stopped);

        shouter.Refuses = false;
        Assert.Equal(1, await running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
        running.Dispose();
        _running = null;

        Assert.Null(ShownText.Machine);
        Assert.Equal("A rusty blade", ShownText.Record("item1", "A rusty blade", "description"));
    }

    /// <summary>
    /// A text that shows a live count (a status line) is a new text each time the count changes: texts that differ only in their numbers are
    /// sent <see cref="ShownTranslation.MaxVariants"/> times at most, also after a restart; other texts still go.
    /// </summary>
    [Fact]
    public async Task A_text_with_a_changing_count_is_not_sent_again_and_again()
    {
        var shouter = new Shouter();
        var running = Start(shouter);

        for (int n = 0; n < 50; n++)
        {
            string status = $"{n * 1234} characters sent, {n} translations kept.";
            ShownText.Of(ShownTextKind.Message, status, status);
            await running.TranslateQueuedAsync(TestContext.Current.CancellationToken);
        }

        ShownText.Record("item1", "A rusty blade", "description");
        await running.TranslateQueuedAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ShownTranslation.MaxVariants + 1, shouter.Sent.Count);

        var again = new Shouter();
        var restarted = Start(again);
        ShownText.Of(ShownTextKind.Message, "99999 characters sent, 77 translations kept.", "99999 characters sent, 77 translations kept.");
        await restarted.TranslateQueuedAsync(TestContext.Current.CancellationToken);
        Assert.Empty(again.Sent);
    }

    /// <summary>
    /// The day's allowance: what has no room is held back and shown as it is, the hold is said, the count survives a restart, and the next day
    /// (UTC) sends the rest.
    /// </summary>
    [Fact]
    public async Task The_daily_allowance_holds_texts_back_until_the_next_day()
    {
        var now = new DateTime(2026, 12, 26, 20, 0, 0, DateTimeKind.Utc);
        var shouter = new Shouter();
        var running = Start(shouter, new TranslationAllowance(30, _usage, () => now));

        ShownText.Record("item1", "A rusty blade", "description");
        ShownText.Record("item2", "A broken sword", "description");
        ShownText.Record("item3", "A heavy jitte", "description");
        Assert.Equal(2, await running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
        Assert.True(running.LimitReached);
        Assert.Equal(0, await running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, shouter.Sent.Count);
        Assert.Equal("A heavy jitte", ShownText.Record("item3", "A heavy jitte", "description"));

        var kept = new TranslationAllowance(30, _usage, () => now);
        Assert.Equal(27, kept.UsedToday);
        Assert.False(kept.TryTake(4));

        now = now.AddHours(5);
        Assert.Equal(1, await running.TranslateQueuedAsync(TestContext.Current.CancellationToken));
        Assert.False(running.LimitReached);
        Assert.Equal(13, running.Allowance!.UsedToday);
    }

    /// <summary>
    /// A request the service refused is not counted against the day's allowance.
    /// </summary>
    [Fact]
    public async Task A_refused_request_is_not_counted()
    {
        var allowance = new TranslationAllowance(1000, null);
        var shouter = new Shouter { Refuses = true };
        var running = Start(shouter, allowance);
        ShownText.Record("item1", "A rusty blade", "description");

        await Assert.ThrowsAsync<MachineTranslationException>(() => running.TranslateQueuedAsync(TestContext.Current.CancellationToken));

        Assert.Equal(0, allowance.UsedToday);
        Assert.Equal(1000, allowance.Left());
    }
}
