using Newtonsoft.Json;

namespace OF_DL.Models.OfdlApi;

public class LatestReleaseApiResponse
{
    [JsonProperty(PropertyName = "tag_name")]
    public string TagName { get; set; } = "";
}
