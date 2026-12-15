using Meitou.Game.Host;

namespace Meitou.Tests.Gameplay;

/// <summary>
/// The user name kept out of the logs (docs/feedback.md): the home folder and the automatic multiplayer name.
/// </summary>
public class UserNameTests
{
    [Fact]
    public void The_home_folder_and_the_automatic_multiplayer_name_are_hidden()
    {
        var home = UserName.HomeOf(@"C:\Users\Sam");
        string? player = UserName.PlayerOf("player-Sam");

        Assert.Equal(@"loaded C:\Users\<username>\save and C:/Users/<username>/x",
            UserName.Hide(@"loaded C:\Users\Sam\save and c:/users/sam/x", home, player));
        Assert.Equal("joining 127.0.0.1:27015 as player-<username>", UserName.Hide("joining 127.0.0.1:27015 as player-Sam", home, player));
        Assert.Equal("seat 1 as player-<username>", UserName.Hide("seat 1 as PLAYER-SAM", home, player));
    }

    [Fact]
    public void Text_without_either_is_returned_as_it_is()
    {
        const string text = "joining as player-Alex from D:/Games";
        Assert.Same(text, UserName.Hide(text, UserName.HomeOf(@"C:\Users\Sam"), UserName.PlayerOf("player-Sam")));
    }

    [Fact]
    public void A_plain_player_name_hides_nothing()
    {
        Assert.Null(UserName.PlayerOf("player"));
        Assert.Equal("seat 1 as player", UserName.Hide("seat 1 as player", null, UserName.PlayerOf("player")));
    }
}
