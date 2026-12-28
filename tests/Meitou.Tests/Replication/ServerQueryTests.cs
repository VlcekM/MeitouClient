using Meitou.Online;

namespace Meitou.Tests.Replication;

/// <summary>
/// The question anyone may ask a server on its game port and its answer (docs/replication.md "Server list"): both are read from strangers'
/// bytes, by the game, the launcher and the list service.
/// </summary>
public class ServerQueryTests
{
    /// <summary>
    /// A server as it describes itself, with a name longer than the wire carries.
    /// </summary>
    static readonly ServerInfo Sample = new(new string('é', 48), "v0.36.0", 67, "clans", 3, 8, new string('a', 64), 12);

    /// <summary>
    /// An answer comes back as it was written, its name cut at a character to the wire's room, and is never longer than the question it
    /// answers; a question shorter than a whole one, another question's answer, a cut answer and an oversized one are all refused. Catches an
    /// answer that amplifies a forged question, and a reader that trusts a length byte.
    /// </summary>
    [Fact]
    public void An_answer_survives_the_wire_and_anything_else_is_refused()
    {
        const ulong nonce = 0x1122334455667788;
        byte[] question = ServerQuery.Request(nonce);
        byte[] answer = ServerQuery.Reply(nonce, Sample);

        Assert.True(ServerQuery.TryReadRequest(question, out ulong asked));
        Assert.Equal(nonce, asked);
        Assert.False(ServerQuery.TryReadRequest(question.AsSpan(0, question.Length - 1), out _));
        Assert.False(ServerQuery.TryReadRequest(answer, out _));
        Assert.True(answer.Length <= question.Length);

        Assert.True(ServerQuery.TryReadReply(answer, nonce, out var read));
        Assert.Equal(Sample with { Name = new string('é', 48) }, read);
        Assert.False(ServerQuery.TryReadReply(answer, nonce + 1, out _));
        // The trailing flags byte is optional for older servers, so drop two bytes to truncate the required mods hash.
        Assert.False(ServerQuery.TryReadReply(answer.AsSpan(0, answer.Length - 2), nonce, out _));
        Assert.False(ServerQuery.TryReadReply(question, nonce, out _));
        Assert.False(ServerQuery.TryReadReply([.. answer, .. new byte[ServerQuery.PayloadBytes]], nonce, out _));

        Assert.True(ServerQuery.TryPayload(ServerQuery.Datagram(answer), out var payload));
        Assert.True(payload.SequenceEqual(answer));
        Assert.False(ServerQuery.TryPayload(answer, out _));
    }

    /// <summary>
    /// A name of more bytes than the wire carries is cut at a whole character, and a text whose length byte passes its room is refused.
    /// </summary>
    [Fact]
    public void A_text_is_cut_to_its_room_and_a_longer_one_refused()
    {
        var wide = Sample with { Name = new string('漢', 48) };
        byte[] answer = ServerQuery.Reply(7, wide);

        Assert.True(ServerQuery.TryReadReply(answer, 7, out var read));
        Assert.Equal(new string('漢', 32), read.Name);

        // The name's length byte follows the magic, the nonce and four 16-bit numbers.
        answer[20] = 200;
        Assert.False(ServerQuery.TryReadReply(answer, 7, out _));
    }

    /// <summary>
    /// A stranger's server name loses what would break a list: control characters, bidirectional overrides and zero-width characters go, white
    /// space runs become one space, and the name is cut to its length.
    /// </summary>
    [Fact]
    public void A_server_name_is_cleaned()
    {
        Assert.Equal("My server #1", ServerText.CleanName("  My\tserver\r\n #1\u0007  "));
        Assert.Equal("abcdef", ServerText.CleanName("abc‮def​"));
        Assert.Equal(ServerText.MaxNameLength, ServerText.CleanName(new string('x', 500)).Length);
        Assert.Equal("", ServerText.CleanName(null));
        Assert.Equal("v0.36.0", ServerText.CleanToken("v0.36.0 é\n", 32));
    }
}
