using Newtonsoft.Json;

namespace OF_DL.Models.Dtos.Common;

public class VideoDto
{
    [JsonProperty("mp4")] public string Mp4 { get; set; } = "";
}
