namespace ConsoleModeSwitcher.Models;

public sealed class ProfileListItem
{
    public ProfileListItem(string name, string summary)
    {
        Name = name;
        Summary = summary;
    }

    public string Name { get; }
    public string Summary { get; }
    public bool IsUsed { get; set; }
}
