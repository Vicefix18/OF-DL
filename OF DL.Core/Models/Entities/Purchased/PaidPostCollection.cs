using MessageEntities = OF_DL.Models.Entities.Messages;

namespace OF_DL.Models.Entities.Purchased;

public class PaidPostCollection
{
    public List<MessageEntities.Medium> PaidPostMedia { get; set; } = [];

    public List<ListItem> PaidPostObjects { get; set; } = [];

    public Dictionary<long, string> PaidPosts { get; set; } = [];
}
