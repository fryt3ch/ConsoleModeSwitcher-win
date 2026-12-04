namespace ConsoleModeSwitcher.Models;

public sealed class GameRuleItem
{
    public GameRuleItem(string key, string game, string profile, string profileSummary)
    {
        Key = key;
        Game = game;
        Profile = profile;
        ProfileSummary = profileSummary;
    }

    public string Key { get; }
    public string Game { get; }
    public string Profile { get; }
    public string ProfileSummary { get; }
}
