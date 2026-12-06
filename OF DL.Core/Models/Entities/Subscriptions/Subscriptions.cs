namespace OF_DL.Models.Entities.Subscriptions;

public class Subscriptions
{
    public List<ListItem> List { get; set; } = [];

    public bool HasMore { get; set; }
}
