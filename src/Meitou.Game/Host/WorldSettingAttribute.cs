namespace Meitou.Game.Host;

/// <summary>
/// A user setting that sets the world, not the player's own view of it. On a server it is the server's: sent to every client and changed only by
/// the host (<see cref="UserConfig.WorldSettings"/>, docs/replication.md "World settings"). A setting a running world cannot take never carries it.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
sealed class WorldSettingAttribute : Attribute;
