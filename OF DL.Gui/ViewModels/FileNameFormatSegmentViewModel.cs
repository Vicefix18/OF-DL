namespace OF_DL.Gui.ViewModels;

public sealed class FileNameFormatSegmentViewModel(string text, string foreground)
{
    public string Text { get; } = text;

    public string Foreground { get; } = foreground;
}
