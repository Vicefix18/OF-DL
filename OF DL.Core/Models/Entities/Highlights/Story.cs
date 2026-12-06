namespace OF_DL.Models.Entities.Highlights;

public class Story
{
    public long Id { get; set; }

    public DateTime? CreatedAt { get; set; }

    public List<Medium>? Media { get; set; }
}
