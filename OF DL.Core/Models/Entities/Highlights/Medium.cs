using OF_DL.Models.Entities.Common;

namespace OF_DL.Models.Entities.Highlights;

public class Medium
{
    public long Id { get; set; }

    public string? Type { get; set; }

    public bool CanView { get; set; }

    public DateTime? CreatedAt { get; set; }

    public Files? Files { get; set; }

    public int? Duration { get; set; }
}
