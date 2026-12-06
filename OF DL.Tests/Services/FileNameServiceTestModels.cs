namespace OF_DL.Tests.Services;

internal sealed class TestInfo
{
    public long Id { get; set; }
    public string? Text { get; set; }
    public DateTime CreatedAt { get; set; }
}

internal sealed class TestAuthor
{
    public long Id { get; set; }
}

internal sealed class TestMedia
{
    public long Id { get; set; }
    public TestMediaFiles Files { get; set; } = new();
}

internal sealed class TestMediaFiles
{
    public TestMediaFull? Full { get; set; } = new();
    public object? Drm { get; set; }
}

internal sealed class TestMediaFull
{
    public string? Url { get; set; }
}
