using OF_DL.Models.Entities.Common;

namespace OF_DL.Models.Entities.Streams;

public class Medium
{
    public long Id { get; set; }

    public string? Type { get; set; }

    public bool CanView { get; set; }

    public Files? Files { get; set; }

    public int? Duration { get; set; }
}
