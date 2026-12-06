using MessageEntities = OF_DL.Models.Entities.Messages;

namespace OF_DL.Models.Entities.Purchased;

public class PaidMessageCollection
{
    public List<MessageEntities.Medium> PaidMessageMedia { get; set; } = [];

    public List<ListItem> PaidMessageObjects { get; set; } = [];

    public Dictionary<long, string> PaidMessages { get; set; } = [];
}
