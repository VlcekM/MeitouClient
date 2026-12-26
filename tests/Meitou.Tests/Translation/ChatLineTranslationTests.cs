using Meitou.Translation;

namespace Meitou.Tests.Translation;

/// <summary>
/// A player's own translation of the chat they read (<see cref="ChatLineTranslation"/>): each text sent once, a line already in the language left
/// as it is, the day's allowance and a refusal.
/// </summary>
public sealed class ChatLineTranslationTests
{
    /// <summary>
    /// A fake service: answers "de:" and the text, says it detected <see cref="Detected"/>, counts what it got, or refuses.
    /// </summary>
    sealed class Echo : IMachineTranslator
    {
        /// <summary>
        /// The language it says it detected.
        /// </summary>
        public string Detected { get; set; } = "en";

        /// <summary>
        /// Whether it refuses.
        /// </summary>
        public bool Refuses { get; set; }

        /// <summary>
        /// How many texts it was sent.
        /// </summary>
        public int Sent { get; private set; }

        /// <inheritdoc/>
        public TranslatorKind Kind => TranslatorKind.Google;

        /// <inheritdoc/>
        public Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from, CancellationToken cancel)
        {
            if (Refuses) throw new MachineTranslationException("refused");

            Sent += html.Count;
            return Task.FromResult<IReadOnlyList<MachineTranslated?>>([.. html.Select(h => new MachineTranslated("de: " + h, Detected))]);
        }
    }

    /// <summary>
    /// A line comes back translated under its key; the same text again is answered from memory without sending it.
    /// </summary>
    [Fact]
    public async Task A_line_is_translated_and_the_same_text_is_not_sent_again()
    {
        var echo = new Echo();
        using var chat = new ChatLineTranslation(echo, "de_DE", null);

        await chat.Offer(1, "hello there");
        await chat.Offer(2, "hello there");

        Assert.True(chat.TryTake(out long key, out string text));
        Assert.Equal((1L, "de: hello there"), (key, text));
        Assert.True(chat.TryTake(out key, out text));
        Assert.Equal((2L, "de: hello there"), (key, text));
        Assert.Equal(1, echo.Sent);
        Assert.Equal(TranslatorKind.Google, chat.Kind);
    }

    /// <summary>
    /// A line the service finds already in the language stays as it is: nothing comes back for it.
    /// </summary>
    [Fact]
    public async Task A_line_already_in_the_language_stays_as_it_is()
    {
        using var chat = new ChatLineTranslation(new Echo { Detected = "de" }, "de_DE", null);

        await chat.Offer(1, "Hallo zusammen");

        Assert.False(chat.TryTake(out _, out _));
    }

    /// <summary>
    /// Past the day's allowance a line is not sent and stays as it is; a refused request is not counted and is said.
    /// </summary>
    [Fact]
    public async Task The_allowance_holds_lines_back_and_a_refusal_is_not_counted()
    {
        var echo = new Echo();
        var allowance = new TranslationAllowance(12, null);
        using var chat = new ChatLineTranslation(echo, "de_DE", allowance);

        await chat.Offer(1, "hello there");
        await chat.Offer(2, "good morning");
        Assert.Equal(1, echo.Sent);
        Assert.Equal(11, allowance.UsedToday);

        echo.Refuses = true;
        using var refused = new ChatLineTranslation(echo, "de_DE", allowance);
        await refused.Offer(3, "a");
        Assert.Equal(11, allowance.UsedToday);
        Assert.Equal("refused", refused.LastError);
    }
}
