using System.Net;
using System.Text;
using OF_DL.Helpers;

namespace OF_DL.Utils;

internal static class HttpUtil
{
    private static HttpClient Client { get; set; } = new(new HttpClientHandler
    {
        AllowAutoRedirect = true
        //Proxy = null
    });

    public static async Task<byte[]> PostData(string url, Dictionary<string, string> headers, string postData)
    {
        string mediaType = postData.StartsWith('{') ? "application/json" : "application/x-www-form-urlencoded";
        HttpResponseMessage response = await PerformOperation(async () =>
        {
            StringContent content = new(postData, Encoding.UTF8, mediaType);
            //ByteArrayContent content = new ByteArrayContent(postData);

            return await Post(url, headers, content);
        });

        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return bytes;
    }

    public static async Task<byte[]> PostData(string url, Dictionary<string, string> headers, byte[] postData)
    {
        HttpResponseMessage response = await PerformOperation(async () =>
        {
            ByteArrayContent content = new(postData);

            return await Post(url, headers, content);
        });

        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return bytes;
    }

    public static async Task<byte[]> PostData(string url, Dictionary<string, string> headers,
        Dictionary<string, string> postData)
    {
        HttpResponseMessage response = await PerformOperation(async () =>
        {
            FormUrlEncodedContent content = new(postData);

            return await Post(url, headers, content);
        });

        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return bytes;
    }

    public static async Task<string> GetWebSource(string url, Dictionary<string, string>? headers = null)
    {
        HttpResponseMessage response = await PerformOperation(async () => await Get(url, headers));

        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return Encoding.UTF8.GetString(bytes);
    }

    public static async Task<byte[]> GetBinary(string url, Dictionary<string, string>? headers = null)
    {
        HttpResponseMessage response = await PerformOperation(async () => await Get(url, headers));

        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return bytes;
    }

    public static string GetString(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static async Task<HttpResponseMessage> Get(string url, Dictionary<string, string>? headers = null)
    {
        HttpRequestMessage request = new() { RequestUri = new Uri(url), Method = HttpMethod.Get };

        if (headers != null)
        {
            foreach (KeyValuePair<string, string> header in headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return await Send(request);
    }

    private static async Task<HttpResponseMessage> Post(string url, Dictionary<string, string>? headers = null,
        HttpContent? content = null)
    {
        HttpRequestMessage request = new() { RequestUri = new Uri(url), Method = HttpMethod.Post, Content = content };

        if (headers != null)
        {
            foreach (KeyValuePair<string, string> header in headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return await Send(request);
    }

    private static async Task<HttpResponseMessage> Send(HttpRequestMessage request) => await Client.SendAsync(request);

    private static async Task<HttpResponseMessage> PerformOperation(Func<Task<HttpResponseMessage>> operation)
    {
        HttpResponseMessage response = await operation();

        int retryCount = 0;

        while (retryCount < Constants.WidevineMaxRetries && response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            //
            // We've hit a rate limit, so we should wait before retrying.
            //
            int retryAfterSeconds =
                Constants.WidevineRetryDelay * (retryCount + 1); // Default retry time. Increases with each retry.
            if (response.Headers.RetryAfter is { Delta.TotalSeconds: > 0 })
            {
                retryAfterSeconds =
                    (int)response.Headers.RetryAfter.Delta.Value.TotalSeconds +
                    1; // Add 1 second to ensure we wait a bit longer than the suggested time
            }

            await Task.Delay(retryAfterSeconds * 1000); // Peform the delay

            response = await operation();
            retryCount++;
        }

        response.EnsureSuccessStatusCode(); // Throw an exception if the response is not successful

        return response;
    }
}
