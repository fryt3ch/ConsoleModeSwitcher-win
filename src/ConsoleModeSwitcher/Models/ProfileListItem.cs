namespace ConsoleModeSwitcher.Models;

public sealed class ProfileListItem
{
    public ProfileListItem(string id, string name, string summary)
    {
        Id = id;
        Name = name;
        Summary = summary;
    }

    public string Id { get; }
    public string Name { get; }
    public string Summary { get; }
    public bool IsUsed { get; set; }
    public bool IsConsole { get; set; }
}
