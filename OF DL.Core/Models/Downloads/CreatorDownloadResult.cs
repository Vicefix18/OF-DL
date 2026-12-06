namespace OF_DL.Models.Downloads;

public class CreatorDownloadResult
{
    public int PaidPostCount { get; set; }

    public int PostCount { get; set; }

    public int ArchivedCount { get; set; }

    public int StreamsCount { get; set; }

    public int StoriesCount { get; set; }

    public int HighlightsCount { get; set; }

    public int MessagesCount { get; set; }

    public int PaidMessagesCount { get; set; }
}

public class UserListResult
{
    public Dictionary<string, long> Users { get; set; } = [];

    public Dictionary<string, DateTime?> ExpirationDates { get; set; } = [];

    public Dictionary<string, long> Lists { get; set; } = [];

    public string? IgnoredListError { get; set; }
}

public class ListUserSelectionResult
{
    public Dictionary<string, long> SelectedUsers { get; set; } = [];

    public List<string> UnavailableUsernames { get; set; } = [];
}
