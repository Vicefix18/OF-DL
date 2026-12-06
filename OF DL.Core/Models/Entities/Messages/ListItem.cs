using OF_DL.Models.Entities.Common;

namespace OF_DL.Models.Entities.Messages;

public class ListItem
{
    public long Id { get; set; }

    public string? Text { get; set; }

    public string? Price { get; set; }

    public string? CanPurchaseReason { get; set; }

    public DateTime? CreatedAt { get; set; }

    public List<object>? Previews { get; set; }

    public List<Medium>? Media { get; set; }

    public FromUser? FromUser { get; set; }
}
