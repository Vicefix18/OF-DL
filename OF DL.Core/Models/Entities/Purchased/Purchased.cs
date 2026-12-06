namespace OF_DL.Models.Entities.Purchased;

public class Purchased
{
    public List<ListItem> List { get; set; } = [];

    public bool HasMore { get; set; }
}
