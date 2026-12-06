namespace OF_DL.Gui.ViewModels;

public sealed class ConfigSelectOptionViewModel(string value, string displayName)
{
    public string Value { get; } = value;

    public string DisplayName { get; } = displayName;
}
