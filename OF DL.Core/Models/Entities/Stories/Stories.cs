namespace OF_DL.Models.Entities.Stories;

public class Stories
{
    public long Id { get; set; }

    public DateTime? CreatedAt { get; set; }

    public List<Medium> Media { get; set; } = [];
}
