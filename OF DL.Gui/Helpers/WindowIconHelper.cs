using Avalonia.Controls;
using Avalonia.Platform;

namespace OF_DL.Gui.Helpers;

internal static class WindowIconHelper
{
    private static readonly Uri s_windowIconUri = new("avares://OF DL.Gui/Assets/icon.ico");

    public static WindowIcon CreateDefaultIcon() => new(AssetLoader.Open(s_windowIconUri));
}
