namespace ConsoleModeSwitcher.Models;

public sealed class GameRuleItem
{
    public GameRuleItem(string key, string game, string profile)
    {
        Key = key;
        Game = game;
        Profile = profile;
    }

    public string Key { get; }
    public string Game { get; }
    public string Profile { get; }
}
