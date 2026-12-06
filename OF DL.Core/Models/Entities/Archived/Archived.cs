namespace OF_DL.Models.Entities.Archived;

public class Archived
{
    public List<ListItem> List { get; set; } = [];

    public bool HasMore { get; set; }

    public string? TailMarker { get; set; }
}
