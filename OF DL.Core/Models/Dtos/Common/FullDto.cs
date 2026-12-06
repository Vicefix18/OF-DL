using Newtonsoft.Json;

namespace OF_DL.Models.Dtos.Common;

public class FullDto
{
    [JsonProperty("url")] public string Url { get; set; } = "";

    [JsonProperty("width")] public int Width { get; set; }

    [JsonProperty("height")] public int Height { get; set; }

    [JsonProperty("size")] public long Size { get; set; }

    [JsonProperty("sources")] public List<object> Sources { get; set; } = [];
}
