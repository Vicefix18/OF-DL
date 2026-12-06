namespace OF_DL.Models.Entities.Streams;

public class StreamsCollection
{
    public List<Medium> StreamMedia { get; set; } = [];
    public List<ListItem> StreamObjects { get; set; } = [];
    public Dictionary<long, string> Streams { get; set; } = [];
}
