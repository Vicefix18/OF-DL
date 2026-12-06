namespace OF_DL.Models.Entities.Messages;

public class MessageCollection
{
    public List<Medium> MessageMedia { get; set; } = [];

    public List<ListItem> MessageObjects { get; set; } = [];

    public Dictionary<long, string> Messages { get; set; } = [];
}
