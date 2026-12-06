using MessageEntities = OF_DL.Models.Entities.Messages;

namespace OF_DL.Models.Entities.Purchased;

public class SinglePaidMessageCollection
{
    public List<MessageEntities.Medium> PreviewSingleMessageMedia { get; set; } = [];


    public Dictionary<long, string> PreviewSingleMessages { get; set; } = [];

    public List<MessageEntities.Medium> SingleMessageMedia { get; set; } = [];

    public List<MessageEntities.SingleMessage> SingleMessageObjects { get; set; } = [];

    public Dictionary<long, string> SingleMessages { get; set; } = [];
}
