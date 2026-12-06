using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OF_DL.Enumerations;
using OF_DL.Helpers;
using OF_DL.Models;
using OF_DL.Models.Entities.Common;
using OF_DL.Models.Mappers;
using OF_DL.Models.OfdlApi;
using OF_DL.Widevine;
using Serilog;
using static OF_DL.Utils.HttpUtil;
using ArchivedDtos = OF_DL.Models.Dtos.Archived;
using ArchivedEntities = OF_DL.Models.Entities.Archived;
using Constants = OF_DL.Helpers.Constants;
using HighlightDtos = OF_DL.Models.Dtos.Highlights;
using HighlightEntities = OF_DL.Models.Entities.Highlights;
using ListDtos = OF_DL.Models.Dtos.Lists;
using ListEntities = OF_DL.Models.Entities.Lists;
using MessageDtos = OF_DL.Models.Dtos.Messages;
using MessageEntities = OF_DL.Models.Entities.Messages;
using PostDtos = OF_DL.Models.Dtos.Posts;
using PostEntities = OF_DL.Models.Entities.Posts;
using PurchasedDtos = OF_DL.Models.Dtos.Purchased;
using PurchasedEntities = OF_DL.Models.Entities.Purchased;
using SinglePostCollection = OF_DL.Models.Entities.Posts.SinglePostCollection;
using StoriesDtos = OF_DL.Models.Dtos.Stories;
using StoryEntities = OF_DL.Models.Entities.Stories;
using StreamEntities = OF_DL.Models.Entities.Streams;
using StreamsDtos = OF_DL.Models.Dtos.Streams;
using SubscriptionEntities = OF_DL.Models.Entities.Subscriptions;
using SubscriptionsDtos = OF_DL.Models.Dtos.Subscriptions;
using UserDtos = OF_DL.Models.Dtos.Users;
using UserEntities = OF_DL.Models.Entities.Users;

namespace OF_DL.Services;

public class ApiService(IAuthService authService, IConfigService configService, IDbService dbService)
    : IApiService
{
    private const int MaxAttempts = 30;
    private const int DelayBetweenAttempts = 3000;
    private static readonly JsonSerializerSettings s_mJsonSerializerSettings;
    private static DateTime? s_cachedDynamicRulesExpiration;
    private static DynamicRules? s_cachedDynamicRules;

    static ApiService() =>
        s_mJsonSerializerSettings = new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Ignore };


    /// <summary>
    /// Builds signed headers for API requests using dynamic rules.
    /// </summary>
    /// <param name="path">The API path.</param>
    /// <param name="queryParams">The query string.</param>
    /// <returns>Signed headers required by the API.</returns>
    public Dictionary<string, string> GetDynamicHeaders(string path, string queryParams)
    {
        Log.Debug("Calling GetDynamicHeaders");
        Log.Debug("Path: {Path}", path);
        Log.Debug("Query Params: {QueryParams}", queryParams);

        DynamicRules? root;

        //Check if we have a cached version of the dynamic rules
        if (s_cachedDynamicRules != null && s_cachedDynamicRulesExpiration.HasValue &&
            DateTime.UtcNow < s_cachedDynamicRulesExpiration)
        {
            Log.Debug("Using cached dynamic rules");
            root = s_cachedDynamicRules;
        }
        else
        {
            // Rules are only read from the local rules.json (there is no remote rules source in this fork).
            Log.Debug("Using dynamic rules from local file");
            root = JsonConvert.DeserializeObject<DynamicRules>(File.ReadAllText("rules.json"));

            // Cache the rules for a few minutes to avoid re-reading the file on every request.
            s_cachedDynamicRules = root;
            s_cachedDynamicRulesExpiration = DateTime.UtcNow.AddMinutes(5);
        }

        if (root == null)
        {
            throw new Exception("Unable to parse dynamic rules. Root is null");
        }

        if (root.ChecksumConstant == null || root.ChecksumIndexes.Count == 0 || root.Prefix == null ||
            root.Suffix == null || root.AppToken == null)
        {
            throw new Exception("Invalid dynamic rules. Missing required fields");
        }

        if (authService.CurrentAuth == null)
        {
            throw new Exception("Auth service is null");
        }

        if (authService.CurrentAuth.UserId == null || authService.CurrentAuth.Cookie == null ||
            authService.CurrentAuth.UserAgent == null || authService.CurrentAuth.XBc == null)
        {
            throw new Exception("Auth service is missing required fields");
        }

        DateTimeOffset dto = DateTime.UtcNow;
        long timestamp = dto.ToUnixTimeMilliseconds();

        string input = $"{root.StaticParam}\n{timestamp}\n{path + queryParams}\n{authService.CurrentAuth.UserId}";
        byte[] inputBytes = Encoding.UTF8.GetBytes(input);
        byte[] hashBytes = SHA1.HashData(inputBytes);
        string hashString = Convert.ToHexStringLower(hashBytes);

        int checksum = root.ChecksumIndexes.Aggregate(0, (current, number) => current + hashString[number]) +
                       root.ChecksumConstant.Value;
        string sign = $"{root.Prefix}:{hashString}:{checksum.ToString("X").ToLower()}:{root.Suffix}";

        Dictionary<string, string> headers = new()
        {
            { "accept", "application/json, text/plain" },
            { "app-token", root.AppToken },
            { "cookie", authService.CurrentAuth.Cookie },
            { "sign", sign },
            { "time", timestamp.ToString() },
            { "user-id", authService.CurrentAuth.UserId },
            { "user-agent", authService.CurrentAuth.UserAgent },
            { "x-bc", authService.CurrentAuth.XBc }
        };
        return headers;
    }

    private bool HasSignedRequestAuth()
    {
        Auth? currentAuth = authService.CurrentAuth;
        return currentAuth is { UserId: not null, Cookie: not null, UserAgent: not null, XBc: not null };
    }


    /// <summary>
    /// Retrieves user information from the API.
    /// </summary>
    /// <param name="endpoint">The user endpoint.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>The user entity when available.</returns>
    public async Task<UserEntities.User?> GetUserInfo(string endpoint, CancellationToken cancellationToken = default)
    {
        Log.Debug($"Calling GetUserInfo: {endpoint}");

        if (!HasSignedRequestAuth())
        {
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            UserEntities.User user = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() }, { "order", "publish_date_asc" }
            };

            HttpClient client = GetHttpClient();
            using HttpResponseMessage response = await SendWithRetryAsync(
                () => BuildHttpRequestMessage(getParams, endpoint),
                client,
                $"GetUserInfo {endpoint}",
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return user;
            }

            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            UserDtos.UserDto? userDto =
                JsonConvert.DeserializeObject<UserDtos.UserDto>(body, s_mJsonSerializerSettings);
            user = UserMapper.FromDto(userDto) ?? new UserEntities.User();
            return user;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return null;
    }

    /// <summary>
    /// Retrieves user information by ID.
    /// </summary>
    /// <param name="endpoint">The user list endpoint.</param>
    /// <returns>A JSON object when available.</returns>
    public async Task<JObject?> GetUserInfoById(string endpoint, CancellationToken cancellationToken = default)
    {
        if (!HasSignedRequestAuth())
        {
            return null;
        }

        try
        {
            HttpClient client = GetHttpClient();
            using HttpResponseMessage response = await SendWithRetryAsync(
                () => BuildHttpRequestMessage([], endpoint),
                client,
                $"GetUserInfoById {endpoint}",
                cancellationToken);

            response.EnsureSuccessStatusCode();
            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            // if the content creator doesn't exist, we get a 200 response, but the content isn't usable
            // so let's not throw an exception, since "content creator no longer exists" is handled elsewhere
            // which means we won't get loads of exceptions
            if (body.Equals("[]"))
            {
                return null;
            }

            JObject jObject = JObject.Parse(body);

            return jObject;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return null;
    }

    /// <summary>
    /// Retrieves active subscriptions.
    /// </summary>
    /// <param name="endpoint">The subscriptions endpoint.</param>
    /// <param name="includeRestricted">Whether to include restricted subscriptions.</param>
    /// <returns>A username-to-userId map.</returns>
    public async Task<(Dictionary<string, long> Users, Dictionary<string, DateTime?> ExpirationDates)?> GetActiveSubscriptions(string endpoint, bool includeRestricted)
    {
        Dictionary<string, string> getParams = new()
        {
            { "offset", "0" },
            { "limit", Constants.ApiPageSize.ToString() },
            { "type", "active" },
            { "format", "infinite" }
        };

        return await GetAllSubscriptions(getParams, endpoint, includeRestricted);
    }


    /// <summary>
    /// Retrieves expired subscriptions.
    /// </summary>
    /// <param name="endpoint">The subscriptions endpoint.</param>
    /// <param name="includeRestricted">Whether to include restricted subscriptions.</param>
    /// <returns>A username-to-userId map.</returns>
    public async Task<(Dictionary<string, long> Users, Dictionary<string, DateTime?> ExpirationDates)?> GetExpiredSubscriptions(string endpoint, bool includeRestricted)
    {
        Dictionary<string, string> getParams = new()
        {
            { "offset", "0" },
            { "limit", Constants.ApiPageSize.ToString() },
            { "type", "expired" },
            { "format", "infinite" }
        };

        Log.Debug("Calling GetExpiredSubscriptions");

        return await GetAllSubscriptions(getParams, endpoint, includeRestricted);
    }


    /// <summary>
    /// Retrieves the user's lists.
    /// </summary>
    /// <param name="endpoint">The lists endpoint.</param>
    /// <returns>A list name to list ID map.</returns>
    public async Task<Dictionary<string, long>?> GetLists(string endpoint)
    {
        Log.Debug("Calling GetLists");

        if (!HasSignedRequestAuth())
        {
            return null;
        }

        try
        {
            Dictionary<string, string> getParams = new()
            {
                { "offset", "0" },
                { "skip_users", "all" },
                { "limit", Constants.ApiPageSize.ToString() },
                { "format", "infinite" }
            };
            Dictionary<string, long> lists = [];
            while (true)
            {
                string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient());

                if (body == null)
                {
                    break;
                }

                ListDtos.UserListDto? userListDto = JsonConvert.DeserializeObject<ListDtos.UserListDto>(body);
                ListEntities.UserList userList = UserListsMapper.FromDto(userListDto);

                foreach (ListEntities.UserListItem listItem in userList.List)
                {
                    if (IsStringOnlyDigits(listItem.Id) && !lists.ContainsKey(listItem.Name))
                    {
                        lists.Add(listItem.Name, Convert.ToInt64(listItem.Id));
                    }
                }

                if (userList.HasMore)
                {
                    AdvanceOffsetByLimit(getParams);
                }
                else
                {
                    break;
                }
            }

            return lists;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return null;
    }

    /// <summary>
    /// Retrieves usernames in a specific list.
    /// </summary>
    /// <param name="endpoint">The list users endpoint.</param>
    /// <returns>The usernames in the list.</returns>
    public async Task<List<string>?> GetListUsers(string endpoint)
    {
        Log.Debug($"Calling GetListUsers - {endpoint}");

        if (!HasSignedRequestAuth())
        {
            return null;
        }

        try
        {
            Dictionary<string, string> getParams =
                new() { { "offset", "0" }, { "limit", Constants.ApiPageSize.ToString() } };
            List<string> users = [];

            while (true)
            {
                string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient());
                if (body == null)
                {
                    break;
                }

                List<ListDtos.UsersListDto>? usersListDto =
                    JsonConvert.DeserializeObject<List<ListDtos.UsersListDto>>(body);
                List<ListEntities.UsersList> usersList = UserListsMapper.FromDto(usersListDto);

                if (usersList.Count <= 0)
                {
                    break;
                }

                users.AddRange(usersList.Select(ul => ul.Username));

                if (usersList.Count < GetLimit(getParams, Constants.ApiPageSize))
                {
                    break;
                }

                AdvanceOffsetByLimit(getParams);
            }

            return users;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return null;
    }


    /// <summary>
    /// Retrieves media URLs for stories or highlights.
    /// </summary>
    /// <param name="mediatype">The media type to fetch.</param>
    /// <param name="endpoint">The endpoint to query.</param>
    /// <param name="username">Optional username context.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A mediaId-to-URL map.</returns>
    public async Task<Dictionary<long, string>?> GetMedia(MediaType mediatype,
        string endpoint,
        string? username,
        string folder,
        CancellationToken cancellationToken = default)
    {
        Log.Debug($"Calling GetMedia - {username}");

        if (!HasSignedRequestAuth())
        {
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<long, string> returnUrls = [];
            Dictionary<string, string> getParams = [];

            switch (mediatype)
            {
                case MediaType.Stories:
                    getParams = new Dictionary<string, string>
                    {
                        { "limit", Constants.ApiPageSize.ToString() },
                        { "order", "publish_date_desc" },
                        { "skip_users", "all" }
                    };
                    break;

                case MediaType.Highlights:
                    getParams = new Dictionary<string, string>
                    {
                        { "limit", Constants.ApiHighlightsPageSize.ToString() },
                        { "offset", "0" },
                        { "skip_users", "all" }
                    };
                    break;
            }

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient(),
                cancellationToken);

            if (string.IsNullOrWhiteSpace(body))
            {
                Log.Warning("GetMedia returned empty response for {Endpoint}", endpoint);
                return returnUrls;
            }

            if (mediatype == MediaType.Stories)
            {
                Log.Debug("Media Stories - " + endpoint);

                List<StoriesDtos.StoryDto>? storiesDto =
                    DeserializeJson<List<StoriesDtos.StoryDto>>(body, s_mJsonSerializerSettings);
                List<StoryEntities.Stories> stories = StoriesMapper.FromDto(storiesDto);

                foreach (StoryEntities.Stories story in stories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DateTime? storyCreatedAt = story.Media.Count > 0 ? story.Media[0].CreatedAt : null;
                    if (storyCreatedAt.HasValue)
                    {
                        await dbService.AddStory(folder, story.Id, "", "0", false, false, storyCreatedAt.Value);
                    }
                    else if (story.CreatedAt.HasValue)
                    {
                        await dbService.AddStory(folder, story.Id, "", "0", false, false, story.CreatedAt.Value);
                    }
                    else
                    {
                        await dbService.AddStory(folder, story.Id, "", "0", false, false, DateTime.Now);
                    }

                    if (story.Media.Count > 0)
                    {
                        foreach (StoryEntities.Medium medium in story.Media)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            string? mediaUrl = medium.Files.Full?.Url;
                            if (string.IsNullOrEmpty(mediaUrl))
                            {
                                continue;
                            }

                            string? mediaType = ResolveMediaType(medium.Type);
                            if (mediaType == null)
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, story.Id, mediaUrl, null, null, null,
                                "Stories", mediaType, false, false, null);

                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (medium.CanView)
                            {
                                returnUrls.TryAdd(medium.Id, mediaUrl);
                            }
                        }
                    }
                }
            }
            else if (mediatype == MediaType.Highlights)
            {
                List<string> highlightIds = [];
                HighlightDtos.HighlightsDto? highlightsDto =
                    DeserializeJson<HighlightDtos.HighlightsDto>(body, s_mJsonSerializerSettings);
                HighlightEntities.Highlights highlights = HighlightsMapper.FromDto(highlightsDto);

                if (highlights.HasMore)
                {
                    AdvanceOffsetByLimit(getParams);
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Log.Debug("Media Highlights - " + endpoint);

                        string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                            cancellationToken);
                        if (string.IsNullOrWhiteSpace(loopbody))
                        {
                            Log.Warning("Received empty body from API");
                            break;
                        }

                        HighlightDtos.HighlightsDto? newHighlightsDto =
                            DeserializeJson<HighlightDtos.HighlightsDto>(loopbody, s_mJsonSerializerSettings);
                        HighlightEntities.Highlights newHighlights = HighlightsMapper.FromDto(newHighlightsDto);

                        highlights.List.AddRange(newHighlights.List);
                        if (!newHighlights.HasMore)
                        {
                            break;
                        }

                        AdvanceOffsetByLimit(getParams);
                    }
                }

                foreach (HighlightEntities.ListItem list in highlights.List)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!highlightIds.Contains(list.Id.ToString()))
                    {
                        highlightIds.Add(list.Id.ToString());
                    }
                }

                foreach (string highlightId in highlightIds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Dictionary<string, string> highlightHeaders =
                        GetDynamicHeaders("/api2/v2/stories/highlights/" + highlightId, "");

                    HttpClient highlightClient = GetHttpClient();

                    HttpRequestMessage highlightRequest = new(HttpMethod.Get,
                        $"https://onlyfans.com/api2/v2/stories/highlights/{highlightId}");

                    foreach (KeyValuePair<string, string> keyValuePair in highlightHeaders)
                    {
                        highlightRequest.Headers.Add(keyValuePair.Key, keyValuePair.Value);
                    }

                    using HttpResponseMessage highlightResponse =
                        await highlightClient.SendAsync(highlightRequest, cancellationToken);
                    highlightResponse.EnsureSuccessStatusCode();
                    string highlightBody = await highlightResponse.Content.ReadAsStringAsync(cancellationToken);
                    HighlightDtos.HighlightMediaDto? highlightMediaDto =
                        DeserializeJson<HighlightDtos.HighlightMediaDto>(highlightBody, s_mJsonSerializerSettings);
                    HighlightEntities.HighlightMedia highlightMedia = HighlightsMapper.FromDto(highlightMediaDto);

                    foreach (HighlightEntities.Story item in highlightMedia.Stories)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        DateTime? createdAt = item.Media is { Count: > 0 }
                            ? item.Media[0].CreatedAt
                            : null;

                        if (createdAt.HasValue)
                        {
                            await dbService.AddStory(folder, item.Id, "", "0", false, false, createdAt.Value);
                        }
                        else if (item.CreatedAt.HasValue)
                        {
                            await dbService.AddStory(folder, item.Id, "", "0", false, false, item.CreatedAt.Value);
                        }
                        else
                        {
                            await dbService.AddStory(folder, item.Id, "", "0", false, false, DateTime.Now);
                        }

                        if (item.Media is not { Count: > 0 } || !item.Media[0].CanView)
                        {
                            continue;
                        }

                        string? storyUrl = item.Media[0].Files?.Full?.Url;
                        string storyUrlValue = storyUrl ?? string.Empty;
                        foreach (HighlightEntities.Medium medium in item.Media)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                            await dbService.AddMedia(folder, medium.Id, item.Id, storyUrlValue, null, null, null,
                                "Stories", mediaType, false, false, null);
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (!returnUrls.ContainsKey(medium.Id) && !string.IsNullOrEmpty(storyUrl))
                            {
                                returnUrls.Add(medium.Id, storyUrl);
                            }
                        }
                    }
                }
            }

            return returnUrls;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return null;
    }


    /// <summary>
    /// Retrieves paid posts and their media.
    /// </summary>
    /// <param name="endpoint">The paid posts endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="username">The creator username.</param>
    /// <param name="paidPostIds">A list to collect paid media IDs.</param>
    /// <param name="statusReporter">Status reporter.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A paid post collection.</returns>
    public async Task<PurchasedEntities.PaidPostCollection> GetPaidPosts(string endpoint, string folder,
        string username,
        List<long> paidPostIds, IStatusReporter statusReporter, CancellationToken cancellationToken = default)
    {
        Log.Debug($"Calling GetPaidPosts - {username}");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PurchasedEntities.PaidPostCollection paidPostCollection = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "skip_users", "all" },
                { "order", "publish_date_desc" },
                { "format", "infinite" },
                { "author", username }
            };

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken);
            PurchasedDtos.PurchasedDto? paidPostsDto =
                DeserializeJson<PurchasedDtos.PurchasedDto>(body, s_mJsonSerializerSettings);
            PurchasedEntities.Purchased paidPosts = PurchasedMapper.FromDto(paidPostsDto);
            statusReporter.ReportStatus($"Getting Paid Posts - Found {paidPosts.List.Count}");
            if (paidPosts.HasMore)
            {
                AdvanceOffsetByLimit(getParams);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                        cancellationToken);
                    PurchasedDtos.PurchasedDto? newPaidPostsDto =
                        DeserializeJson<PurchasedDtos.PurchasedDto>(loopbody, s_mJsonSerializerSettings);
                    PurchasedEntities.Purchased newPaidPosts = PurchasedMapper.FromDto(newPaidPostsDto);

                    paidPosts.List.AddRange(newPaidPosts.List);
                    statusReporter.ReportStatus($"Getting Paid Posts - Found {paidPosts.List.Count}");
                    if (!newPaidPosts.HasMore)
                    {
                        break;
                    }

                    AdvanceOffsetByLimit(getParams);
                }
            }

            List<PurchasedEntities.ListItem> paidPostList = paidPosts.List;
            foreach (PurchasedEntities.ListItem purchase in paidPostList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (purchase.ResponseType != "post" || purchase.Media is not { Count: > 0 })
                {
                    continue;
                }

                List<long> previewIds = [];
                if (purchase.Previews != null)
                {
                    for (int i = 0; i < purchase.Previews.Count; i++)
                    {
                        if (purchase.Previews[i] is long previewId)
                        {
                            if (!previewIds.Contains(previewId))
                            {
                                previewIds.Add(previewId);
                            }
                        }
                    }
                }
                else if (purchase.Preview != null)
                {
                    for (int i = 0; i < purchase.Preview.Count; i++)
                    {
                        if (purchase.Preview[i] is long previewId)
                        {
                            if (!previewIds.Contains(previewId))
                            {
                                previewIds.Add(previewId);
                            }
                        }
                    }
                }

                DateTime createdAt = purchase.CreatedAt ?? purchase.PostedAt ?? DateTime.Now;
                bool isArchived = purchase.IsArchived ?? false;
                await dbService.AddPost(folder, purchase.Id, purchase.Text ?? "",
                    purchase.Price ?? "0",
                    purchase is { Price: not null, IsOpened: true }, isArchived, createdAt);
                paidPostCollection.PaidPostObjects.Add(purchase);
                foreach (MessageEntities.Medium medium in purchase.Media)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!previewIds.Contains(medium.Id))
                    {
                        paidPostIds.Add(medium.Id);
                    }

                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    string mediaType = ResolveMediaType(medium.Type) ?? "";
                    string? fullUrl = medium.Files?.Full?.Url;
                    bool isPreview = previewIds.Contains(medium.Id);

                    if (previewIds.Count > 0)
                    {
                        bool has = previewIds.Any(cus => cus.Equals(medium.Id));
                        if (!has && medium.CanView && !string.IsNullOrEmpty(fullUrl))
                        {
                            if (!paidPostCollection.PaidPosts.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id, fullUrl,
                                null, null, null, "Posts",
                                mediaType, isPreview, false, null);
                            paidPostCollection.PaidPostMedia.Add(medium);
                        }
                        else if (!has && medium.CanView &&
                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                     out string cloudFrontKeyPairId))
                        {
                            if (paidPostCollection.PaidPosts.ContainsKey(medium.Id))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id,
                                manifestDash, null, null, null, "Posts", mediaType, isPreview, false, null);
                            paidPostCollection.PaidPosts.Add(medium.Id,
                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                            paidPostCollection.PaidPostMedia.Add(medium);
                        }
                    }
                    else
                    {
                        if (medium.CanView && !string.IsNullOrEmpty(fullUrl))
                        {
                            if (!paidPostCollection.PaidPosts.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id, fullUrl,
                                null, null, null, "Posts",
                                mediaType, isPreview, false, null);
                            paidPostCollection.PaidPostMedia.Add(medium);
                        }
                        else if (medium.CanView &&
                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                     out string cloudFrontKeyPairId))
                        {
                            if (paidPostCollection.PaidPosts.ContainsKey(medium.Id))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id,
                                manifestDash, null, null, null, "Posts", mediaType, isPreview, false, null);
                            paidPostCollection.PaidPosts.Add(medium.Id,
                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                            paidPostCollection.PaidPostMedia.Add(medium);
                        }
                    }
                }
            }

            return paidPostCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new PurchasedEntities.PaidPostCollection();
    }


    /// <summary>
    /// Retrieves posts and their media.
    /// </summary>
    /// <param name="endpoint">The posts endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="paidPostIds">Paid post media IDs to skip.</param>
    /// <param name="statusReporter">Status reporter.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A post collection.</returns>
    public async Task<PostEntities.PostCollection> GetPosts(string endpoint, string folder, List<long> paidPostIds,
        IStatusReporter statusReporter, CancellationToken cancellationToken = default)
    {
        Log.Debug($"Calling GetPosts - {endpoint}");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PostEntities.PostCollection postCollection = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "order", "publish_date_desc" },
                { "format", "infinite" },
                { "skip_users", "all" }
            };

            DownloadDateSelection downloadDateSelection = DownloadDateSelection.before;
            DateTime? downloadAsOf = null;

            if (configService.CurrentConfig is { DownloadOnlySpecificDates: true, CustomDate: not null })
            {
                downloadDateSelection = configService.CurrentConfig.DownloadDateSelection;
                downloadAsOf = configService.CurrentConfig.CustomDate;
            }
            else if (configService.CurrentConfig.DownloadPostsIncrementally)
            {
                DateTime? mostRecentPostDate = await dbService.GetMostRecentPostDate(folder);
                if (mostRecentPostDate.HasValue)
                {
                    downloadDateSelection = DownloadDateSelection.after;
                    downloadAsOf = mostRecentPostDate.Value.AddMinutes(-5); // Back track a little for a margin of error
                }
            }

            UpdateGetParamsForDateSelection(
                downloadDateSelection,
                ref getParams,
                downloadAsOf);

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient(),
                cancellationToken);
            PostDtos.PostDto? postsDto =
                DeserializeJson<PostDtos.PostDto>(body, s_mJsonSerializerSettings);
            PostEntities.Post posts = PostMapper.FromDto(postsDto);
            statusReporter.ReportStatus($"Getting Posts - Found {posts.List.Count}");
            if (posts.HasMore)
            {
                if (!TryAdvanceTailMarkerPagination(downloadDateSelection, ref getParams, null, posts.TailMarker,
                        endpoint))
                {
                    posts.HasMore = false;
                }

                while (posts.HasMore)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                        cancellationToken);
                    PostDtos.PostDto? newPostsDto =
                        DeserializeJson<PostDtos.PostDto>(loopbody, s_mJsonSerializerSettings);
                    PostEntities.Post newposts = PostMapper.FromDto(newPostsDto);

                    posts.List.AddRange(newposts.List);
                    statusReporter.ReportStatus($"Getting Posts - Found {posts.List.Count}");
                    if (!newposts.HasMore)
                    {
                        break;
                    }

                    if (!TryAdvanceTailMarkerPagination(downloadDateSelection, ref getParams, posts.TailMarker,
                            newposts.TailMarker, endpoint))
                    {
                        break;
                    }

                    posts.TailMarker = newposts.TailMarker;
                }
            }

            List<PostEntities.ListItem> postList = posts.List;
            foreach (PostEntities.ListItem post in postList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (configService.CurrentConfig.SkipAds)
                {
                    if (!string.IsNullOrEmpty(post.RawText) &&
                        (post.RawText.Contains("#ad") || post.RawText.Contains("/trial/") ||
                         post.RawText.Contains("#announcement")))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(post.Text) &&
                        (post.Text.Contains("#ad") || post.Text.Contains("/trial/") ||
                         post.Text.Contains("#announcement")))
                    {
                        continue;
                    }
                }

                List<long> postPreviewIds = [];
                if (post.Preview is { Count: > 0 })
                {
                    for (int i = 0; i < post.Preview.Count; i++)
                    {
                        if (post.Preview[i] is not long previewId)
                        {
                            continue;
                        }

                        if (!postPreviewIds.Contains(previewId))
                        {
                            postPreviewIds.Add(previewId);
                        }
                    }
                }

                await dbService.AddPost(folder, post.Id, !string.IsNullOrEmpty(post.RawText) ? post.RawText : "",
                    post.Price ?? "0", post is { Price: not null, IsOpened: true },
                    post.IsArchived, post.PostedAt);

                postCollection.PostObjects.Add(post);

                if (post.Media is not { Count: > 0 })
                {
                    continue;
                }

                foreach (PostEntities.Medium medium in post.Media)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                    string? fullUrl = medium.Files?.Full?.Url;
                    string? previewUrl = medium.Files?.Preview?.Url;
                    bool isPreview = postPreviewIds.Contains(medium.Id);

                    if (medium.CanView && medium.Files?.Drm == null)
                    {
                        bool has = paidPostIds.Any(cus => cus.Equals(medium.Id));
                        if (!has && !string.IsNullOrEmpty(fullUrl))
                        {
                            if (!postCollection.Posts.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, post.Id, fullUrl, null, null, null,
                                "Posts", mediaType, isPreview, false, null);
                            postCollection.PostMedia.Add(medium);
                        }
                        else if (!has && string.IsNullOrEmpty(fullUrl) && !string.IsNullOrEmpty(previewUrl))
                        {
                            if (!postCollection.Posts.TryAdd(medium.Id, previewUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, post.Id, previewUrl, null, null, null,
                                "Posts", mediaType, isPreview, false, null);
                            postCollection.PostMedia.Add(medium);
                        }
                    }
                    else if (medium.CanView &&
                             TryGetDrmInfo(medium.Files, out string manifestDash, out string cloudFrontPolicy,
                                 out string cloudFrontSignature, out string cloudFrontKeyPairId))
                    {
                        bool has = paidPostIds.Any(cus => cus.Equals(medium.Id));
                        if (has || postCollection.Posts.ContainsKey(medium.Id))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, post.Id, manifestDash, null, null, null,
                            "Posts", mediaType, isPreview, false, null);
                        postCollection.Posts.Add(medium.Id,
                            $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{post.Id}");
                        postCollection.PostMedia.Add(medium);
                    }
                }
            }

            return postCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new PostEntities.PostCollection();
    }

    /// <summary>
    /// Retrieves a single post and its media.
    /// </summary>
    /// <param name="endpoint">The post endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A single post collection.</returns>
    public async Task<SinglePostCollection> GetPost(string endpoint, string folder,
        CancellationToken cancellationToken = default)
    {
        Log.Debug($"Calling GetPost - {endpoint}");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            SinglePostCollection singlePostCollection = new();
            Dictionary<string, string> getParams = new() { { "skip_users", "all" } };

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient(),
                cancellationToken);
            PostDtos.SinglePostDto? singlePostDto =
                DeserializeJson<PostDtos.SinglePostDto>(body, s_mJsonSerializerSettings);
            PostEntities.SinglePost singlePost = PostMapper.FromDto(singlePostDto);

            if (singlePostDto != null)
            {
                List<long> postPreviewIds = [];
                if (singlePost.Preview is { Count: > 0 })
                {
                    for (int i = 0; i < singlePost.Preview.Count; i++)
                    {
                        if (singlePost.Preview[i] is not long previewId)
                        {
                            continue;
                        }

                        if (!postPreviewIds.Contains(previewId))
                        {
                            postPreviewIds.Add(previewId);
                        }
                    }
                }

                await dbService.AddPost(folder, singlePost.Id,
                    !string.IsNullOrEmpty(singlePost.Text) ? singlePost.Text : "",
                    singlePost.Price ?? "0",
                    singlePost is { Price: not null, IsOpened: true }, singlePost.IsArchived,
                    singlePost.PostedAt);
                singlePostCollection.SinglePostObjects.Add(singlePost);

                if (singlePost.Media == null || singlePost.Media.Count <= 0)
                {
                    return singlePostCollection;
                }

                foreach (PostEntities.Medium medium in singlePost.Media)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                    bool isPreview = postPreviewIds.Contains(medium.Id);
                    string? fullUrl = medium.Files?.Full?.Url;
                    string? previewUrl = medium.Files?.Preview?.Url;

                    if (medium.CanView && medium.Files?.Drm == null)
                    {
                        switch (configService.CurrentConfig.DownloadVideoResolution)
                        {
                            case VideoResolution.source:
                                if (!string.IsNullOrEmpty(fullUrl))
                                {
                                    if (singlePostCollection.SinglePosts.TryAdd(medium.Id, fullUrl))
                                    {
                                        await dbService.AddMedia(folder, medium.Id, singlePost.Id,
                                            fullUrl, null, null, null, "Posts", mediaType, isPreview, false, null);
                                        singlePostCollection.SinglePostMedia.Add(medium);
                                    }
                                }

                                break;
                            case VideoResolution._240:
                                string? video240 = medium.VideoSources?._240;
                                if (!string.IsNullOrEmpty(video240))
                                {
                                    if (singlePostCollection.SinglePosts.TryAdd(medium.Id, video240))
                                    {
                                        await dbService.AddMedia(folder, medium.Id, singlePost.Id, video240, null,
                                            null, null, "Posts", mediaType, isPreview, false, null);
                                        singlePostCollection.SinglePostMedia.Add(medium);
                                    }
                                }

                                break;
                            case VideoResolution._720:
                                string? video720 = medium.VideoSources?._720;
                                if (!string.IsNullOrEmpty(video720))
                                {
                                    if (singlePostCollection.SinglePosts.TryAdd(medium.Id, video720))
                                    {
                                        await dbService.AddMedia(folder, medium.Id, singlePost.Id, video720, null,
                                            null, null, "Posts", mediaType, isPreview, false, null);
                                        singlePostCollection.SinglePostMedia.Add(medium);
                                    }
                                }

                                break;
                        }
                    }
                    else if (medium.CanView &&
                             TryGetDrmInfo(medium.Files, out string manifestDash, out string cloudFrontPolicy,
                                 out string cloudFrontSignature, out string cloudFrontKeyPairId))
                    {
                        if (singlePostCollection.SinglePosts.ContainsKey(medium.Id))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, singlePost.Id, manifestDash, null, null,
                            null, "Posts", mediaType, isPreview, false, null);
                        singlePostCollection.SinglePosts.Add(medium.Id,
                            $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{singlePost.Id}");
                        singlePostCollection.SinglePostMedia.Add(medium);
                    }
                    else if (!string.IsNullOrEmpty(previewUrl) && medium.Files?.Full == null)
                    {
                        if (!singlePostCollection.SinglePosts.TryAdd(medium.Id, previewUrl))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, singlePost.Id, previewUrl, null, null, null,
                            "Posts", mediaType, isPreview, false, null);
                        singlePostCollection.SinglePostMedia.Add(medium);
                    }
                }
            }

            return singlePostCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new SinglePostCollection();
    }

    /// <summary>
    /// Retrieves streams and their media.
    /// </summary>
    /// <param name="endpoint">The streams endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="paidPostIds">Paid post media IDs to skip.</param>
    /// <param name="statusReporter">Status reporter.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A streams collection.</returns>
    public async Task<StreamEntities.StreamsCollection> GetStreams(string endpoint, string folder,
        List<long> paidPostIds,
        IStatusReporter statusReporter, CancellationToken cancellationToken = default)
    {
        Log.Debug($"Calling GetStreams - {endpoint}");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StreamEntities.StreamsCollection streamsCollection = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "order", "publish_date_desc" },
                { "format", "infinite" },
                { "skip_users", "all" }
            };

            DownloadDateSelection downloadDateSelection = DownloadDateSelection.before;
            if (configService.CurrentConfig is { DownloadOnlySpecificDates: true, CustomDate: not null })
            {
                downloadDateSelection = configService.CurrentConfig.DownloadDateSelection;
            }

            UpdateGetParamsForDateSelection(
                downloadDateSelection,
                ref getParams,
                configService.CurrentConfig.CustomDate);

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient(),
                cancellationToken);
            StreamsDtos.StreamsDto? streamsDto =
                DeserializeJson<StreamsDtos.StreamsDto>(body, s_mJsonSerializerSettings);
            StreamEntities.Streams streams = StreamsMapper.FromDto(streamsDto);
            statusReporter.ReportStatus($"Getting Streams - Found {streams.List.Count}");
            if (streams.HasMore)
            {
                if (!TryAdvanceTailMarkerPagination(downloadDateSelection, ref getParams, null, streams.TailMarker,
                        endpoint))
                {
                    streams.HasMore = false;
                }

                while (streams.HasMore)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                        cancellationToken);
                    StreamsDtos.StreamsDto? newStreamsDto =
                        DeserializeJson<StreamsDtos.StreamsDto>(loopbody, s_mJsonSerializerSettings);
                    StreamEntities.Streams newstreams = StreamsMapper.FromDto(newStreamsDto);

                    streams.List.AddRange(newstreams.List);
                    statusReporter.ReportStatus($"Getting Streams - Found {streams.List.Count}");
                    if (!newstreams.HasMore)
                    {
                        break;
                    }

                    if (!TryAdvanceTailMarkerPagination(downloadDateSelection, ref getParams, streams.TailMarker,
                            newstreams.TailMarker, endpoint))
                    {
                        break;
                    }

                    streams.TailMarker = newstreams.TailMarker;
                }
            }

            List<StreamEntities.ListItem> streamList = streams.List;
            foreach (StreamEntities.ListItem stream in streamList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<long> streamPreviewIds = [];
                if (stream.Preview is { Count: > 0 })
                {
                    for (int i = 0; i < stream.Preview.Count; i++)
                    {
                        if (stream.Preview[i] is not long previewId)
                        {
                            continue;
                        }

                        if (!streamPreviewIds.Contains(previewId))
                        {
                            streamPreviewIds.Add(previewId);
                        }
                    }
                }

                await dbService.AddPost(folder, stream.Id, !string.IsNullOrEmpty(stream.Text) ? stream.Text : "",
                    stream.Price ?? "0", stream is { Price: not null, IsOpened: true },
                    stream.IsArchived, stream.PostedAt);

                streamsCollection.StreamObjects.Add(stream);

                if (stream.Media is not { Count: > 0 })
                {
                    continue;
                }

                foreach (StreamEntities.Medium medium in stream.Media)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                    string? fullUrl = medium.Files?.Full?.Url;
                    bool isPreview = streamPreviewIds.Contains(medium.Id);

                    if (medium.CanView && medium.Files?.Drm == null)
                    {
                        bool has = paidPostIds.Any(cus => cus.Equals(medium.Id));
                        if (has || string.IsNullOrEmpty(fullUrl))
                        {
                            continue;
                        }

                        if (!streamsCollection.Streams.TryAdd(medium.Id, fullUrl))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, stream.Id, fullUrl, null, null, null,
                            "Posts", mediaType, isPreview, false, null);
                        streamsCollection.StreamMedia.Add(medium);
                    }
                    else if (medium.CanView &&
                             TryGetDrmInfo(medium.Files, out string manifestDash, out string cloudFrontPolicy,
                                 out string cloudFrontSignature, out string cloudFrontKeyPairId))
                    {
                        bool has = paidPostIds.Any(cus => cus.Equals(medium.Id));
                        if (has || streamsCollection.Streams.ContainsKey(medium.Id))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, stream.Id, manifestDash, null, null, null,
                            "Posts", mediaType, isPreview, false, null);
                        streamsCollection.Streams.Add(medium.Id,
                            $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{stream.Id}");
                        streamsCollection.StreamMedia.Add(medium);
                    }
                }
            }

            return streamsCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new StreamEntities.StreamsCollection();
    }


    /// <summary>
    /// Retrieves archived posts and their media.
    /// </summary>
    /// <param name="endpoint">The archived posts endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="statusReporter">Status reporter.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>An archived collection.</returns>
    public async Task<ArchivedEntities.ArchivedCollection> GetArchived(string endpoint, string folder,
        IStatusReporter statusReporter, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetArchived - {Endpoint}", endpoint);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArchivedEntities.ArchivedCollection archivedCollection = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "order", "publish_date_desc" },
                { "skip_users", "all" },
                { "format", "infinite" },
                { "label", "archived" },
                { "counters", "1" }
            };

            DownloadDateSelection downloadDateSelection = DownloadDateSelection.before;
            if (configService.CurrentConfig is { DownloadOnlySpecificDates: true, CustomDate: not null })
            {
                downloadDateSelection = configService.CurrentConfig.DownloadDateSelection;
            }

            UpdateGetParamsForDateSelection(
                downloadDateSelection,
                ref getParams,
                configService.CurrentConfig.CustomDate);

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken) ?? throw new Exception("Failed to retrieve archived posts. Received null response.");
            ArchivedDtos.ArchivedDto? archivedDto =
                DeserializeJson<ArchivedDtos.ArchivedDto>(body, s_mJsonSerializerSettings);
            ArchivedEntities.Archived archived = ArchivedMapper.FromDto(archivedDto);
            statusReporter.ReportStatus($"Getting Archived Posts - Found {archived.List.Count}");
            if (archived.HasMore)
            {
                if (!TryAdvanceTailMarkerPagination(downloadDateSelection, ref getParams, null, archived.TailMarker,
                        endpoint))
                {
                    archived.HasMore = false;
                }

                while (archived.HasMore)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                                           cancellationToken) ??
                                       throw new Exception(
                                           "Failed to retrieve archived posts. Received null response.");
                    ArchivedDtos.ArchivedDto? newarchivedDto =
                        DeserializeJson<ArchivedDtos.ArchivedDto>(loopbody, s_mJsonSerializerSettings);
                    ArchivedEntities.Archived newarchived = ArchivedMapper.FromDto(newarchivedDto);

                    archived.List.AddRange(newarchived.List);
                    statusReporter.ReportStatus($"Getting Archived Posts - Found {archived.List.Count}");
                    if (!newarchived.HasMore)
                    {
                        break;
                    }

                    if (!TryAdvanceTailMarkerPagination(downloadDateSelection, ref getParams, archived.TailMarker,
                            newarchived.TailMarker, endpoint))
                    {
                        break;
                    }

                    archived.TailMarker = newarchived.TailMarker;
                }
            }

            foreach (ArchivedEntities.ListItem archive in archived.List)
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<long> previewids = [];
                if (archive.Preview != null)
                {
                    for (int i = 0; i < archive.Preview.Count; i++)
                    {
                        if (archive.Preview[i] is long previewId)
                        {
                            if (!previewids.Contains(previewId))
                            {
                                previewids.Add(previewId);
                            }
                        }
                    }
                }

                await dbService.AddPost(folder, archive.Id, archive.Text ?? "",
                    archive.Price ?? "0",
                    archive is { Price: not null, IsOpened: true }, archive.IsArchived, archive.PostedAt);

                archivedCollection.ArchivedPostObjects.Add(archive);

                if (archive.Media is not { Count: > 0 })
                {
                    continue;
                }

                foreach (ArchivedEntities.Medium medium in archive.Media)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                    string? fullUrl = medium.Files?.Full?.Url;
                    bool isPreview = previewids.Contains(medium.Id);

                    if (medium.CanView && !string.IsNullOrEmpty(fullUrl))
                    {
                        if (!archivedCollection.ArchivedPosts.TryAdd(medium.Id, fullUrl))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, archive.Id, fullUrl, null, null, null,
                            "Posts", mediaType, isPreview, false, null);
                        archivedCollection.ArchivedPostMedia.Add(medium);
                    }
                    else if (medium.CanView &&
                             TryGetDrmInfo(medium.Files, out string manifestDash, out string cloudFrontPolicy,
                                 out string cloudFrontSignature, out string cloudFrontKeyPairId))
                    {
                        if (archivedCollection.ArchivedPosts.ContainsKey(medium.Id))
                        {
                            continue;
                        }

                        await dbService.AddMedia(folder, medium.Id, archive.Id, manifestDash, null, null, null,
                            "Posts", mediaType, isPreview, false, null);
                        archivedCollection.ArchivedPosts.Add(medium.Id,
                            $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{archive.Id}");
                        archivedCollection.ArchivedPostMedia.Add(medium);
                    }
                }
            }

            return archivedCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new ArchivedEntities.ArchivedCollection();
    }


    /// <summary>
    /// Retrieves messages and their media.
    /// </summary>
    /// <param name="endpoint">The messages endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="statusReporter">Status reporter.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A message collection.</returns>
    public async Task<MessageEntities.MessageCollection> GetMessages(string endpoint, string folder,
        IStatusReporter statusReporter, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetMessages - {Endpoint}", endpoint);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            MessageEntities.MessageCollection messageCollection = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() }, { "order", "desc" }, { "skip_users", "all" }
            };
            long currentUserId = GetCurrentUserIdOrDefault();

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken);
            MessageDtos.MessagesDto? messagesDto =
                DeserializeJson<MessageDtos.MessagesDto>(body, s_mJsonSerializerSettings);
            MessageEntities.Messages messages = MessagesMapper.FromDto(messagesDto);
            statusReporter.ReportStatus($"Getting Messages - Found {messages.List.Count}");
            if (messages.HasMore)
            {
                if (!TryUpdateMessageCursor(getParams, messages.List, endpoint))
                {
                    messages.HasMore = false;
                }

                while (messages.HasMore)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                        cancellationToken);
                    MessageDtos.MessagesDto? newMessagesDto =
                        DeserializeJson<MessageDtos.MessagesDto>(loopbody, s_mJsonSerializerSettings);
                    MessageEntities.Messages newMessages = MessagesMapper.FromDto(newMessagesDto);

                    messages.List.AddRange(newMessages.List);
                    statusReporter.ReportStatus($"Getting Messages - Found {messages.List.Count}");
                    if (!newMessages.HasMore)
                    {
                        break;
                    }

                    if (!TryUpdateMessageCursor(getParams, newMessages.List, endpoint))
                    {
                        break;
                    }
                }
            }

            foreach (MessageEntities.ListItem list in messages.List)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (configService.CurrentConfig.SkipAds)
                {
                    if (!string.IsNullOrEmpty(list.Text) &&
                        (list.Text.Contains("#ad") || list.Text.Contains("/trial/")))
                    {
                        continue;
                    }
                }

                List<long> messagePreviewIds = [];

                if (list.Previews is { Count: > 0 })
                {
                    for (int i = 0; i < list.Previews.Count; i++)
                    {
                        if (list.Previews[i] is not long previewId)
                        {
                            continue;
                        }

                        if (!messagePreviewIds.Contains(previewId))
                        {
                            messagePreviewIds.Add(previewId);
                        }
                    }
                }

                if (configService.CurrentConfig.IgnoreOwnMessages && list.FromUser?.Id == currentUserId)
                {
                    continue;
                }

                if (IsOutsideConfiguredDateRange(list.CreatedAt))
                {
                    continue;
                }

                DateTime createdAt = list.CreatedAt ?? DateTime.Now;
                await dbService.AddMessage(folder, list.Id, list.Text ?? "", list.Price ?? "0",
                    list.CanPurchaseReason == "opened" ||
                    (list.CanPurchaseReason == "opened" && ((bool?)null ?? false)), false,
                    createdAt,
                    list.FromUser?.Id ?? int.MinValue);

                messageCollection.MessageObjects.Add(list);

                if (list.CanPurchaseReason != "opened" && list.Media is { Count: > 0 })
                {
                    foreach (MessageEntities.Medium medium in list.Media ?? [])
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                        string? fullUrl = medium.Files?.Full?.Url;
                        bool isPreview = messagePreviewIds.Contains(medium.Id);

                        if (medium.CanView && !string.IsNullOrEmpty(fullUrl))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (!messageCollection.Messages.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, list.Id, fullUrl, null, null, null,
                                "Messages", mediaType, isPreview, false, null);
                            messageCollection.MessageMedia.Add(medium);
                        }
                        else if (medium.CanView &&
                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                     out string cloudFrontKeyPairId))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (messageCollection.Messages.ContainsKey(medium.Id))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, list.Id, manifestDash, null, null, null,
                                "Messages", mediaType, isPreview, false, null);
                            messageCollection.Messages.Add(medium.Id,
                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{list.Id}");
                            messageCollection.MessageMedia.Add(medium);
                        }
                    }
                }
                else if (messagePreviewIds.Count > 0)
                {
                    foreach (MessageEntities.Medium medium in list.Media ?? [])
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                        string? fullUrl = medium.Files?.Full?.Url;
                        bool isPreview = messagePreviewIds.Contains(medium.Id);

                        if (medium.CanView && !string.IsNullOrEmpty(fullUrl) && isPreview)
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (!messageCollection.Messages.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, list.Id, fullUrl, null, null, null,
                                "Messages", mediaType, isPreview, false, null);
                            messageCollection.MessageMedia.Add(medium);
                        }
                        else if (medium.CanView && isPreview &&
                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                     out string cloudFrontKeyPairId))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (messageCollection.Messages.ContainsKey(medium.Id))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, list.Id, manifestDash, null, null, null,
                                "Messages", mediaType, isPreview, false, null);
                            messageCollection.Messages.Add(medium.Id,
                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{list.Id}");
                            messageCollection.MessageMedia.Add(medium);
                        }
                    }
                }
            }

            return messageCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new MessageEntities.MessageCollection();
    }

    /// <summary>
    /// Retrieves a single paid message and its media.
    /// </summary>
    /// <param name="endpoint">The paid message endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A single paid message collection.</returns>
    public async Task<PurchasedEntities.SinglePaidMessageCollection> GetPaidMessage(string endpoint, string folder,
        CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetPaidMessage - {Endpoint}", endpoint);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PurchasedEntities.SinglePaidMessageCollection singlePaidMessageCollection = new();
            Dictionary<string, string> getParams =
                new() { { "limit", Constants.ApiPageSize.ToString() }, { "order", "desc" } };
            long currentUserId = GetCurrentUserIdOrDefault();

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken);
            MessageDtos.SingleMessageDto? messageDto =
                DeserializeJson<MessageDtos.SingleMessageDto>(body, s_mJsonSerializerSettings);
            MessageEntities.SingleMessage message = MessagesMapper.FromDto(messageDto);

            if (configService.CurrentConfig.IgnoreOwnMessages && message.FromUser?.Id == currentUserId)
            {
                return singlePaidMessageCollection;
            }

            DateTime createdAt = message.CreatedAt ?? DateTime.Now;
            await dbService.AddMessage(folder, message.Id, message.Text ?? "",
                message.Price?.ToString() ?? "0", true, false,
                createdAt,
                message.FromUser?.Id ?? int.MinValue);

            singlePaidMessageCollection.SingleMessageObjects.Add(message);

            List<long> messagePreviewIds = [];
            if (message.Previews is { Count: > 0 })
            {
                for (int i = 0; i < message.Previews.Count; i++)
                {
                    if (message.Previews[i] is not long previewId)
                    {
                        continue;
                    }

                    if (!messagePreviewIds.Contains(previewId))
                    {
                        messagePreviewIds.Add(previewId);
                    }
                }
            }

            if (message.Media is not { Count: > 0 })
            {
                return singlePaidMessageCollection;
            }

            foreach (MessageEntities.Medium medium in message.Media)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                string? fullUrl = medium.Files?.Full?.Url;
                bool isPreview = messagePreviewIds.Contains(medium.Id);

                if (!isPreview && medium.CanView && !string.IsNullOrEmpty(fullUrl))
                {
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    if (!singlePaidMessageCollection.SingleMessages.TryAdd(medium.Id, fullUrl))
                    {
                        continue;
                    }

                    await dbService.AddMedia(folder, medium.Id, message.Id, fullUrl, null, null, null,
                        "Messages", mediaType, isPreview, false, null);
                    singlePaidMessageCollection.SingleMessageMedia.Add(medium);
                }
                else if (isPreview && medium.CanView && !string.IsNullOrEmpty(fullUrl))
                {
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    if (!singlePaidMessageCollection.PreviewSingleMessages.TryAdd(medium.Id, fullUrl))
                    {
                        continue;
                    }

                    await dbService.AddMedia(folder, medium.Id, message.Id, fullUrl, null, null, null,
                        "Messages", mediaType, isPreview, false, null);
                    singlePaidMessageCollection.PreviewSingleMessageMedia.Add(medium);
                }
                else if (!isPreview && medium.CanView &&
                         TryGetDrmInfo(medium.Files, out string manifestDash, out string cloudFrontPolicy,
                             out string cloudFrontSignature, out string cloudFrontKeyPairId))
                {
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    if (singlePaidMessageCollection.SingleMessages.ContainsKey(medium.Id))
                    {
                        continue;
                    }

                    await dbService.AddMedia(folder, medium.Id, message.Id, manifestDash, null, null, null,
                        "Messages", mediaType, isPreview, false, null);
                    singlePaidMessageCollection.SingleMessages.Add(medium.Id,
                        $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{message.Id}");
                    singlePaidMessageCollection.SingleMessageMedia.Add(medium);
                }
                else if (isPreview && medium.CanView &&
                         TryGetDrmInfo(medium.Files, out string previewManifestDash,
                             out string previewCloudFrontPolicy, out string previewCloudFrontSignature,
                             out string previewCloudFrontKeyPairId))
                {
                    if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                    {
                        continue;
                    }

                    if (singlePaidMessageCollection.PreviewSingleMessages.ContainsKey(medium.Id))
                    {
                        continue;
                    }

                    await dbService.AddMedia(folder, medium.Id, message.Id, previewManifestDash, null, null,
                        null, "Messages", mediaType, isPreview, false, null);
                    singlePaidMessageCollection.PreviewSingleMessages.Add(medium.Id,
                        $"{previewManifestDash},{previewCloudFrontPolicy},{previewCloudFrontSignature},{previewCloudFrontKeyPairId},{medium.Id},{message.Id}");
                    singlePaidMessageCollection.PreviewSingleMessageMedia.Add(medium);
                }
            }

            return singlePaidMessageCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new PurchasedEntities.SinglePaidMessageCollection();
    }


    /// <summary>
    /// Retrieves paid messages and their media.
    /// </summary>
    /// <param name="endpoint">The paid messages endpoint.</param>
    /// <param name="folder">The creator folder path.</param>
    /// <param name="username">The creator username.</param>
    /// <param name="statusReporter">Status reporter.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A paid message collection.</returns>
    public async Task<PurchasedEntities.PaidMessageCollection> GetPaidMessages(string endpoint, string folder,
        string username,
        IStatusReporter statusReporter, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetPaidMessages - {Username}", username);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PurchasedEntities.PaidMessageCollection paidMessageCollection = new();
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "order", "publish_date_desc" },
                { "format", "infinite" },
                { "author", username },
                { "skip_users", "all" }
            };
            long currentUserId = GetCurrentUserIdOrDefault();

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken);
            PurchasedDtos.PurchasedDto? paidMessagesDto =
                DeserializeJson<PurchasedDtos.PurchasedDto>(body, s_mJsonSerializerSettings);
            PurchasedEntities.Purchased paidMessages = PurchasedMapper.FromDto(paidMessagesDto);
            statusReporter.ReportStatus($"Getting Paid Messages - Found {paidMessages.List.Count}");
            if (paidMessages.HasMore)
            {
                AdvanceOffsetByLimit(getParams);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string loopqueryParams = "?" + string.Join("&", getParams.Select(kvp => $"{kvp.Key}={kvp.Value}"));
                    PurchasedEntities.Purchased newpaidMessages;
                    Dictionary<string, string> loopheaders = GetDynamicHeaders("/api2/v2" + endpoint, loopqueryParams);
                    HttpClient loopclient = GetHttpClient();

                    HttpRequestMessage looprequest =
                        new(HttpMethod.Get, $"{Constants.ApiUrl}{endpoint}{loopqueryParams}");

                    foreach (KeyValuePair<string, string> keyValuePair in loopheaders)
                    {
                        looprequest.Headers.Add(keyValuePair.Key, keyValuePair.Value);
                    }

                    using (HttpResponseMessage loopresponse =
                           await loopclient.SendAsync(looprequest, cancellationToken))
                    {
                        loopresponse.EnsureSuccessStatusCode();
                        string loopbody = await loopresponse.Content.ReadAsStringAsync(cancellationToken);
                        PurchasedDtos.PurchasedDto? newPaidMessagesDto =
                            DeserializeJson<PurchasedDtos.PurchasedDto>(loopbody, s_mJsonSerializerSettings);
                        newpaidMessages = PurchasedMapper.FromDto(newPaidMessagesDto);
                    }

                    paidMessages.List.AddRange(newpaidMessages.List);
                    statusReporter.ReportStatus($"Getting Paid Messages - Found {paidMessages.List.Count}");
                    if (!newpaidMessages.HasMore)
                    {
                        break;
                    }

                    AdvanceOffsetByLimit(getParams);
                }
            }

            List<PurchasedEntities.ListItem> paidMessageList =
                paidMessages.List;
            if (paidMessageList.Count <= 0)
            {
                return paidMessageCollection;
            }

            foreach (PurchasedEntities.ListItem purchase in paidMessageList
                         .Where(p => p.ResponseType == "message")
                         .OrderByDescending(p => p.PostedAt ?? p.CreatedAt))
            {
                cancellationToken.ThrowIfCancellationRequested();
                long fromUserId = purchase.FromUser?.Id ?? long.MinValue;
                if (configService.CurrentConfig.IgnoreOwnMessages && fromUserId == currentUserId)
                {
                    continue;
                }

                if (IsOutsideConfiguredDateRange(purchase.PostedAt ?? purchase.CreatedAt))
                {
                    continue;
                }

                DateTime createdAt = purchase.PostedAt ?? purchase.CreatedAt ?? DateTime.Now;
                await dbService.AddMessage(folder, purchase.Id,
                    purchase.Text ?? "",
                    purchase.Price ?? "0", true, false, createdAt,
                    fromUserId);

                paidMessageCollection.PaidMessageObjects.Add(purchase);
                if (purchase.Media is not { Count: > 0 })
                {
                    continue;
                }

                List<long> previewIds = [];
                if (purchase.Previews != null)
                {
                    for (int i = 0; i < purchase.Previews.Count; i++)
                    {
                        if (purchase.Previews[i] is not long previewId)
                        {
                            continue;
                        }

                        if (!previewIds.Contains(previewId))
                        {
                            previewIds.Add(previewId);
                        }
                    }
                }
                else if (purchase.Preview != null)
                {
                    for (int i = 0; i < purchase.Preview.Count; i++)
                    {
                        if (purchase.Preview[i] is not long previewId)
                        {
                            continue;
                        }

                        if (!previewIds.Contains(previewId))
                        {
                            previewIds.Add(previewId);
                        }
                    }
                }

                foreach (MessageEntities.Medium medium in purchase.Media)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                    string? fullUrl = medium.Files?.Full?.Url;
                    bool isPreview = previewIds.Contains(medium.Id);

                    if (previewIds.Count > 0)
                    {
                        bool has = previewIds.Any(cus => cus.Equals(medium.Id));
                        if (!has && medium.CanView && !string.IsNullOrEmpty(fullUrl))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (!paidMessageCollection.PaidMessages.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id,
                                fullUrl, null, null, null, "Messages", mediaType, isPreview, false,
                                null);
                            paidMessageCollection.PaidMessageMedia.Add(medium);
                        }
                        else if (!has && medium.CanView &&
                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                     out string cloudFrontKeyPairId))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (paidMessageCollection.PaidMessages.ContainsKey(medium.Id))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id,
                                manifestDash, null, null, null, "Messages", mediaType, isPreview, false,
                                null);
                            paidMessageCollection.PaidMessages.Add(medium.Id,
                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                            paidMessageCollection.PaidMessageMedia.Add(medium);
                        }
                    }
                    else
                    {
                        if (medium.CanView && !string.IsNullOrEmpty(fullUrl))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (!paidMessageCollection.PaidMessages.TryAdd(medium.Id, fullUrl))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id,
                                fullUrl, null, null, null, "Messages", mediaType, isPreview, false,
                                null);
                            paidMessageCollection.PaidMessageMedia.Add(medium);
                        }
                        else if (medium.CanView &&
                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                     out string cloudFrontKeyPairId))
                        {
                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                            {
                                continue;
                            }

                            if (paidMessageCollection.PaidMessages.ContainsKey(medium.Id))
                            {
                                continue;
                            }

                            await dbService.AddMedia(folder, medium.Id, purchase.Id,
                                manifestDash, null, null, null, "Messages", mediaType, isPreview, false,
                                null);
                            paidMessageCollection.PaidMessages.Add(medium.Id,
                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                            paidMessageCollection.PaidMessageMedia.Add(medium);
                        }
                    }
                }
            }

            return paidMessageCollection;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return new PurchasedEntities.PaidMessageCollection();
    }

    /// <summary>
    /// Retrieves users that appear in the Purchased tab.
    /// </summary>
    /// <param name="endpoint">The purchased tab endpoint.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A username-to-userId map.</returns>
    public async Task<Dictionary<string, long>> GetPurchasedTabUsers(string endpoint, Dictionary<string, long> users,
        CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetPurchasedTabUsers - {Endpoint}", endpoint);

        try
        {
            Dictionary<string, long> purchasedTabUsers = [];
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "order", "publish_date_desc" },
                { "format", "infinite" },
                { "skip_users", "all" }
            };

            cancellationToken.ThrowIfCancellationRequested();
            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken) ?? throw new Exception("Failed to get purchased tab users. null body returned.");
            PurchasedDtos.PurchasedDto? purchasedDto =
                DeserializeJson<PurchasedDtos.PurchasedDto>(body, s_mJsonSerializerSettings);
            PurchasedEntities.Purchased purchased = PurchasedMapper.FromDto(purchasedDto);
            if (purchased.HasMore)
            {
                AdvanceOffsetByLimit(getParams);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string loopqueryParams = "?" + string.Join("&", getParams.Select(kvp => $"{kvp.Key}={kvp.Value}"));
                    PurchasedEntities.Purchased newPurchased;
                    Dictionary<string, string> loopheaders = GetDynamicHeaders("/api2/v2" + endpoint, loopqueryParams);
                    HttpClient loopclient = GetHttpClient();

                    HttpRequestMessage looprequest =
                        new(HttpMethod.Get, $"{Constants.ApiUrl}{endpoint}{loopqueryParams}");

                    foreach (KeyValuePair<string, string> keyValuePair in loopheaders)
                    {
                        looprequest.Headers.Add(keyValuePair.Key, keyValuePair.Value);
                    }

                    using (HttpResponseMessage loopresponse =
                           await loopclient.SendAsync(looprequest, cancellationToken))
                    {
                        loopresponse.EnsureSuccessStatusCode();
                        string loopbody = await loopresponse.Content.ReadAsStringAsync(cancellationToken);
                        PurchasedDtos.PurchasedDto? newPurchasedDto =
                            DeserializeJson<PurchasedDtos.PurchasedDto>(loopbody, s_mJsonSerializerSettings);
                        newPurchased = PurchasedMapper.FromDto(newPurchasedDto);
                    }

                    purchased.List.AddRange(newPurchased.List);
                    if (!newPurchased.HasMore)
                    {
                        break;
                    }

                    AdvanceOffsetByLimit(getParams);
                }
            }

            if (purchased.List.Count > 0)
            {
                foreach (PurchasedEntities.ListItem purchase in
                         purchased.List.OrderByDescending(p => p.PostedAt ?? p.CreatedAt))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    long fromUserId = purchase.FromUser?.Id ?? 0;
                    long authorId = purchase.Author?.Id ?? 0;

                    if (fromUserId != 0)
                    {
                        if (users.ContainsValue(fromUserId))
                        {
                            string? matchedUsername = users.FirstOrDefault(x => x.Value == fromUserId).Key;
                            if (!string.IsNullOrEmpty(matchedUsername))
                            {
                                purchasedTabUsers.TryAdd(matchedUsername, fromUserId);
                            }
                            else if (!purchasedTabUsers.ContainsKey($"Deleted User - {fromUserId}"))
                            {
                                purchasedTabUsers.Add($"Deleted User - {fromUserId}", fromUserId);
                            }
                        }
                        else
                        {
                            JObject? user = await GetUserInfoById($"/users/list?x[]={fromUserId}", cancellationToken);
                            string? fetchedUsername = user?[fromUserId.ToString()]?["username"]?.ToString();

                            if (string.IsNullOrEmpty(fetchedUsername))
                            {
                                if (!configService.CurrentConfig.BypassContentForCreatorsWhoNoLongerExist &&
                                    !purchasedTabUsers.ContainsKey($"Deleted User - {fromUserId}"))
                                {
                                    purchasedTabUsers.Add($"Deleted User - {fromUserId}", fromUserId);
                                }

                                Log.Debug("Content creator not longer exists - {0}", fromUserId);
                            }
                            else
                            {
                                purchasedTabUsers.TryAdd(fetchedUsername, fromUserId);
                            }
                        }
                    }
                    else if (authorId != 0)
                    {
                        if (users.ContainsValue(authorId))
                        {
                            string? matchedUsername = users.FirstOrDefault(x => x.Value == authorId).Key;
                            if (!string.IsNullOrEmpty(matchedUsername))
                            {
                                if (!purchasedTabUsers.ContainsKey(matchedUsername) &&
                                    users.ContainsKey(matchedUsername))
                                {
                                    purchasedTabUsers.Add(matchedUsername, authorId);
                                }
                            }
                            else if (!purchasedTabUsers.ContainsKey($"Deleted User - {authorId}"))
                            {
                                purchasedTabUsers.Add($"Deleted User - {authorId}", authorId);
                            }
                        }
                        else
                        {
                            JObject? user = await GetUserInfoById($"/users/list?x[]={authorId}", cancellationToken);
                            string? fetchedUsername = user?[authorId.ToString()]?["username"]?.ToString();

                            if (string.IsNullOrEmpty(fetchedUsername))
                            {
                                if (!configService.CurrentConfig.BypassContentForCreatorsWhoNoLongerExist &&
                                    !purchasedTabUsers.ContainsKey($"Deleted User - {authorId}"))
                                {
                                    purchasedTabUsers.Add($"Deleted User - {authorId}", authorId);
                                }

                                Log.Debug("Content creator not longer exists - {0}", authorId);
                            }
                            else if (!purchasedTabUsers.ContainsKey(fetchedUsername) &&
                                     users.ContainsKey(fetchedUsername))
                            {
                                purchasedTabUsers.Add(fetchedUsername, authorId);
                            }
                        }
                    }
                }
            }

            return purchasedTabUsers;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return [];
    }

    /// <summary>
    /// Retrieves Purchased tab content grouped by user.
    /// </summary>
    /// <param name="endpoint">The purchased tab endpoint.</param>
    /// <param name="folder">The base download folder.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>A list of purchased tab collections.</returns>
    public async Task<List<PurchasedEntities.PurchasedTabCollection>> GetPurchasedTab(string endpoint, string folder,
        Dictionary<string, long> users, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetPurchasedTab - {Endpoint}", endpoint);

        try
        {
            Dictionary<long, List<PurchasedEntities.ListItem>> userPurchases = [];
            List<PurchasedEntities.PurchasedTabCollection> purchasedTabCollections = [];
            Dictionary<string, string> getParams = new()
            {
                { "limit", Constants.ApiPageSize.ToString() },
                { "order", "publish_date_desc" },
                { "format", "infinite" },
                { "skip_users", "all" }
            };

            cancellationToken.ThrowIfCancellationRequested();
            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, GetHttpClient(),
                cancellationToken);
            PurchasedDtos.PurchasedDto? purchasedDto =
                DeserializeJson<PurchasedDtos.PurchasedDto>(body, s_mJsonSerializerSettings);
            PurchasedEntities.Purchased purchased = PurchasedMapper.FromDto(purchasedDto);
            if (purchased.HasMore)
            {
                AdvanceOffsetByLimit(getParams);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string loopqueryParams = "?" + string.Join("&", getParams.Select(kvp => $"{kvp.Key}={kvp.Value}"));
                    PurchasedEntities.Purchased newPurchased;
                    Dictionary<string, string> loopheaders = GetDynamicHeaders("/api2/v2" + endpoint, loopqueryParams);
                    HttpClient loopclient = GetHttpClient();

                    HttpRequestMessage looprequest =
                        new(HttpMethod.Get, $"{Constants.ApiUrl}{endpoint}{loopqueryParams}");

                    foreach (KeyValuePair<string, string> keyValuePair in loopheaders)
                    {
                        looprequest.Headers.Add(keyValuePair.Key, keyValuePair.Value);
                    }

                    using (HttpResponseMessage loopresponse =
                           await loopclient.SendAsync(looprequest, cancellationToken))
                    {
                        loopresponse.EnsureSuccessStatusCode();
                        string loopbody = await loopresponse.Content.ReadAsStringAsync(cancellationToken);
                        PurchasedDtos.PurchasedDto? newPurchasedDto =
                            DeserializeJson<PurchasedDtos.PurchasedDto>(loopbody, s_mJsonSerializerSettings);
                        newPurchased = PurchasedMapper.FromDto(newPurchasedDto);
                    }

                    purchased.List.AddRange(newPurchased.List);
                    if (!newPurchased.HasMore)
                    {
                        break;
                    }

                    AdvanceOffsetByLimit(getParams);
                }
            }

            if (purchased.List.Count > 0)
            {
                foreach (PurchasedEntities.ListItem purchase in
                         purchased.List.OrderByDescending(p => p.PostedAt ?? p.CreatedAt))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (purchase.FromUser != null)
                    {
                        if (!userPurchases.TryGetValue(purchase.FromUser.Id,
                                out List<PurchasedEntities.ListItem>? value))
                        {
                            value = [];
                            userPurchases.Add(purchase.FromUser.Id, value);
                        }

                        value.Add(purchase);
                    }
                    else if (purchase.Author != null)
                    {
                        if (!userPurchases.TryGetValue(purchase.Author.Id, out List<PurchasedEntities.ListItem>? value))
                        {
                            value = [];
                            userPurchases.Add(purchase.Author.Id, value);
                        }

                        value.Add(purchase);
                    }
                }
            }

            foreach (KeyValuePair<long, List<PurchasedEntities.ListItem>> user in userPurchases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PurchasedEntities.PurchasedTabCollection purchasedTabCollection = new();
                JObject? userObject = await GetUserInfoById($"/users/list?x[]={user.Key}", cancellationToken);
                purchasedTabCollection.UserId = user.Key;
                string? fetchedUsername = userObject?[user.Key.ToString()]?["username"]?.ToString();
                purchasedTabCollection.Username = !string.IsNullOrEmpty(fetchedUsername)
                    ? fetchedUsername
                    : $"Deleted User - {user.Key}";
                string path = Path.Combine(folder, purchasedTabCollection.Username);
                if (!Path.Exists(path))
                {
                    continue;
                }

                foreach (PurchasedEntities.ListItem purchase in user.Value)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (purchase.Media == null)
                    {
                        Log.Warning(
                            "PurchasedTab purchase media null, setting empty list | userId={UserId} username={Username} purchaseId={PurchaseId} responseType={ResponseType} createdAt={CreatedAt} postedAt={PostedAt}",
                            user.Key, purchasedTabCollection.Username, purchase.Id, purchase.ResponseType,
                            purchase.CreatedAt, purchase.PostedAt);
                        purchase.Media = [];
                    }

                    switch (purchase.ResponseType)
                    {
                        case "post":
                            List<long> previewids = [];
                            if (purchase.Previews != null)
                            {
                                for (int i = 0; i < purchase.Previews.Count; i++)
                                {
                                    if (purchase.Previews[i] is not long previewId)
                                    {
                                        continue;
                                    }

                                    if (!previewids.Contains(previewId))
                                    {
                                        previewids.Add(previewId);
                                    }
                                }
                            }
                            else if (purchase.Preview != null)
                            {
                                for (int i = 0; i < purchase.Preview.Count; i++)
                                {
                                    if (purchase.Preview[i] is not long previewId)
                                    {
                                        continue;
                                    }

                                    if (!previewids.Contains(previewId))
                                    {
                                        previewids.Add(previewId);
                                    }
                                }
                            }

                            DateTime createdAt = purchase.CreatedAt ?? purchase.PostedAt ?? DateTime.Now;
                            bool isArchived = purchase.IsArchived ?? false;
                            await dbService.AddPost(path, purchase.Id,
                                purchase.Text ?? "",
                                purchase.Price ?? "0",
                                purchase is { Price: not null, IsOpened: true },
                                isArchived,
                                createdAt);

                            purchasedTabCollection.PaidPosts.PaidPostObjects.Add(purchase);

                            foreach (MessageEntities.Medium medium in purchase.Media)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                                {
                                    continue;
                                }

                                string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                                string? fullUrl = medium.Files?.Full?.Url;
                                bool isPreview = previewids.Contains(medium.Id);

                                if (previewids.Count > 0)
                                {
                                    bool has = previewids.Any(cus => cus.Equals(medium.Id));
                                    if (!has && medium.CanView && !string.IsNullOrEmpty(fullUrl))
                                    {
                                        if (!purchasedTabCollection.PaidPosts.PaidPosts.TryAdd(medium.Id, fullUrl))
                                        {
                                            continue;
                                        }

                                        await dbService.AddMedia(path, medium.Id, purchase.Id, fullUrl, null,
                                            null, null, "Posts", mediaType, isPreview, false, null);
                                        purchasedTabCollection.PaidPosts.PaidPostMedia.Add(medium);
                                    }
                                    else if (!has && medium.CanView &&
                                             TryGetDrmInfo(medium.Files, out string manifestDash,
                                                 out string cloudFrontPolicy, out string cloudFrontSignature,
                                                 out string cloudFrontKeyPairId))
                                    {
                                        if (purchasedTabCollection.PaidPosts.PaidPosts.ContainsKey(medium.Id))
                                        {
                                            continue;
                                        }

                                        await dbService.AddMedia(path, medium.Id, purchase.Id, manifestDash,
                                            null, null, null, "Posts", mediaType, isPreview, false, null);
                                        purchasedTabCollection.PaidPosts.PaidPosts.Add(medium.Id,
                                            $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                                        purchasedTabCollection.PaidPosts.PaidPostMedia.Add(medium);
                                    }
                                }
                                else
                                {
                                    if (medium.CanView && !string.IsNullOrEmpty(fullUrl))
                                    {
                                        if (!purchasedTabCollection.PaidPosts.PaidPosts.TryAdd(medium.Id, fullUrl))
                                        {
                                            continue;
                                        }

                                        await dbService.AddMedia(path, medium.Id, purchase.Id, fullUrl, null,
                                            null, null, "Posts", mediaType, isPreview, false, null);
                                        purchasedTabCollection.PaidPosts.PaidPostMedia.Add(medium);
                                    }
                                    else if (medium.CanView &&
                                             TryGetDrmInfo(medium.Files, out string manifestDash,
                                                 out string cloudFrontPolicy, out string cloudFrontSignature,
                                                 out string cloudFrontKeyPairId))
                                    {
                                        if (purchasedTabCollection.PaidPosts.PaidPosts.ContainsKey(medium.Id))
                                        {
                                            continue;
                                        }

                                        await dbService.AddMedia(path, medium.Id, purchase.Id, manifestDash,
                                            null, null, null, "Posts", mediaType, isPreview, false, null);
                                        purchasedTabCollection.PaidPosts.PaidPosts.Add(medium.Id,
                                            $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                                        purchasedTabCollection.PaidPosts.PaidPostMedia.Add(medium);
                                    }
                                }
                            }

                            break;
                        case "message":
                            DateTime messageCreatedAt = purchase.PostedAt ?? purchase.CreatedAt ?? DateTime.Now;
                            long fromUserId = purchase.FromUser?.Id ?? long.MinValue;
                            await dbService.AddMessage(path, purchase.Id,
                                purchase.Text ?? "",
                                purchase.Price ?? "0", true, false,
                                messageCreatedAt, fromUserId);

                            purchasedTabCollection.PaidMessages.PaidMessageObjects.Add(purchase);
                            if (purchase.Media is { Count: > 0 })
                            {
                                List<long> paidMessagePreviewIds = [];
                                if (purchase.Previews != null)
                                {
                                    for (int i = 0; i < purchase.Previews.Count; i++)
                                    {
                                        if (purchase.Previews[i] is not long previewId)
                                        {
                                            continue;
                                        }

                                        if (!paidMessagePreviewIds.Contains(previewId))
                                        {
                                            paidMessagePreviewIds.Add(previewId);
                                        }
                                    }
                                }
                                else if (purchase.Preview != null)
                                {
                                    for (int i = 0; i < purchase.Preview.Count; i++)
                                    {
                                        if (purchase.Preview[i] is not long previewId)
                                        {
                                            continue;
                                        }

                                        if (!paidMessagePreviewIds.Contains(previewId))
                                        {
                                            paidMessagePreviewIds.Add(previewId);
                                        }
                                    }
                                }

                                foreach (MessageEntities.Medium medium in purchase.Media)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (paidMessagePreviewIds.Count > 0)
                                    {
                                        string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                                        string? fullUrl = medium.Files?.Full?.Url;
                                        bool isPreview = paidMessagePreviewIds.Contains(medium.Id);
                                        bool has = paidMessagePreviewIds.Any(cus => cus.Equals(medium.Id));
                                        if (!has && medium.CanView && !string.IsNullOrEmpty(fullUrl))
                                        {
                                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                                            {
                                                continue;
                                            }

                                            if (!purchasedTabCollection.PaidMessages.PaidMessages.TryAdd(medium.Id,
                                                    fullUrl))
                                            {
                                                continue;
                                            }

                                            await dbService.AddMedia(path, medium.Id, purchase.Id,
                                                fullUrl, null, null, null, "Messages", mediaType,
                                                isPreview, false, null);
                                            purchasedTabCollection.PaidMessages.PaidMessageMedia.Add(
                                                medium);
                                        }
                                        else if (!has && medium.CanView &&
                                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                                     out string cloudFrontKeyPairId))
                                        {
                                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                                            {
                                                continue;
                                            }

                                            if (purchasedTabCollection.PaidMessages.PaidMessages.ContainsKey(
                                                    medium.Id))
                                            {
                                                continue;
                                            }

                                            await dbService.AddMedia(path, medium.Id, purchase.Id,
                                                manifestDash, null, null, null, "Messages", mediaType,
                                                isPreview, false, null);
                                            purchasedTabCollection.PaidMessages.PaidMessages.Add(medium.Id,
                                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                                            purchasedTabCollection.PaidMessages.PaidMessageMedia.Add(
                                                medium);
                                        }
                                    }
                                    else
                                    {
                                        string mediaType = ResolveMediaType(medium.Type) ?? string.Empty;
                                        string? fullUrl = medium.Files?.Full?.Url;
                                        bool isPreview = paidMessagePreviewIds.Contains(medium.Id);

                                        if (medium.CanView && !string.IsNullOrEmpty(fullUrl))
                                        {
                                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                                            {
                                                continue;
                                            }

                                            if (!purchasedTabCollection.PaidMessages.PaidMessages.TryAdd(medium.Id,
                                                    fullUrl))
                                            {
                                                continue;
                                            }

                                            await dbService.AddMedia(path, medium.Id, purchase.Id,
                                                fullUrl, null, null, null, "Messages", mediaType,
                                                isPreview, false, null);
                                            purchasedTabCollection.PaidMessages.PaidMessageMedia.Add(
                                                medium);
                                        }
                                        else if (medium.CanView &&
                                                 TryGetDrmInfo(medium.Files, out string manifestDash,
                                                     out string cloudFrontPolicy, out string cloudFrontSignature,
                                                     out string cloudFrontKeyPairId))
                                        {
                                            if (!IsMediumDownloadEnabled(medium.Type, medium.Duration))
                                            {
                                                continue;
                                            }

                                            if (purchasedTabCollection.PaidMessages.PaidMessages.ContainsKey(
                                                    medium.Id))
                                            {
                                                continue;
                                            }

                                            await dbService.AddMedia(path, medium.Id, purchase.Id,
                                                manifestDash, null, null, null, "Messages", mediaType,
                                                isPreview, false, null);
                                            purchasedTabCollection.PaidMessages.PaidMessages.Add(medium.Id,
                                                $"{manifestDash},{cloudFrontPolicy},{cloudFrontSignature},{cloudFrontKeyPairId},{medium.Id},{purchase.Id}");
                                            purchasedTabCollection.PaidMessages.PaidMessageMedia.Add(
                                                medium);
                                        }
                                    }
                                }
                            }

                            break;
                    }
                }

                purchasedTabCollections.Add(purchasedTabCollection);
            }

            return purchasedTabCollections;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return [];
    }


    /// <summary>
    /// Retrieves DRM metadata (PSSH, Last-Modified, and duration) from an MPD manifest
    /// </summary>
    /// <param name="mpdUrl">The MPD URL.</param>
    /// <param name="policy">CloudFront policy token.</param>
    /// <param name="signature">CloudFront signature token.</param>
    /// <param name="kvp">CloudFront key pair ID.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Tuple with PSSH, Last-Modified, and duration seconds.</returns>
    public async Task<(string pssh, DateTime lastModified, double? durationSeconds)> GetDrmMpdInfo(
        string mpdUrl, string policy, string signature, string kvp, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetDrmMpdInfo");
        Log.Debug("mpdUrl: {MpdUrl}", mpdUrl);
        Log.Debug("policy: {Policy}", policy);
        Log.Debug("signature: {Signature}", signature);
        Log.Debug("kvp: {Kvp}", kvp);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Auth? currentAuth = authService.CurrentAuth;
            if (currentAuth?.UserAgent == null || currentAuth.Cookie == null)
            {
                throw new Exception("Auth service is missing required fields");
            }

            HttpClient client = new();
            HttpRequestMessage request = new(HttpMethod.Get, mpdUrl);
            request.Headers.Add("user-agent", currentAuth.UserAgent);
            request.Headers.Add("Accept", "*/*");
            request.Headers.Add("Cookie",
                $"CloudFront-Policy={policy}; CloudFront-Signature={signature}; CloudFront-Key-Pair-Id={kvp}; {currentAuth.Cookie};");

            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();

            DateTime lastModified = response.Content.Headers.LastModified?.LocalDateTime ?? DateTime.Now;
            if (response.Content.Headers.LastModified == null
                && response.Headers.TryGetValues("Last-Modified", out IEnumerable<string>? lastModifiedValues))
            {
                string? lastModifiedRaw = lastModifiedValues.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(lastModifiedRaw)
                    && DateTimeOffset.TryParse(lastModifiedRaw, out DateTimeOffset parsedLastModified))
                {
                    lastModified = parsedLastModified.LocalDateTime;
                }
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            XDocument xmlDoc = XDocument.Parse(body);

            XNamespace cenc = "urn:mpeg:cenc:2013";
            List<XElement> psshElements = [.. xmlDoc.Descendants(cenc + "pssh")];
            string pssh = psshElements.Skip(1).FirstOrDefault()?.Value
                          ?? psshElements.FirstOrDefault()?.Value
                          ?? string.Empty;

            string? durationText = xmlDoc.Root?.Attribute("mediaPresentationDuration")?.Value
                                   ?? xmlDoc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Period")
                                       ?.Attribute("duration")?.Value;
            double? durationSeconds = ParseDurationSeconds(durationText);

            return (pssh, lastModified, durationSeconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return (string.Empty, DateTime.Now, null);
    }

    /// <summary>
    /// Retrieves a decryption key via the OFDL fallback service.
    /// </summary>
    /// <param name="drmHeaders">The DRM request headers.</param>
    /// <param name="licenceUrl">The license URL.</param>
    /// <param name="pssh">The PSSH payload.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>The decryption key string.</returns>
    public async Task<string> GetDecryptionKeyOfdl(Dictionary<string, string> drmHeaders, string licenceUrl,
        string pssh, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetDecryptionKeyOfdl");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            HttpClient client = new();
            int attempt = 0;

            OfdlRequest ofdlRequest = new()
            {
                Pssh = pssh,
                LicenseUrl = licenceUrl,
                Headers = JsonConvert.SerializeObject(drmHeaders)
            };

            string json = JsonConvert.SerializeObject(ofdlRequest);

            Log.Debug("Posting to ofdl.tools: {Json}", json);

            while (attempt < MaxAttempts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempt++;

                HttpRequestMessage request = new(HttpMethod.Post, "https://ofdl.tools/WV")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };

                using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!body.TrimStart().StartsWith('{'))
                {
                    return body;
                }

                Log.Debug(
                    "Received JSON object instead of string. Retrying... Attempt {Attempt} of {MaxAttempts}", attempt,
                    MaxAttempts);
                await Task.Delay(DelayBetweenAttempts, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return string.Empty;
    }

    /// <summary>
    /// Retrieves a decryption key using the local CDM integration.
    /// </summary>
    /// <param name="drmHeaders">The DRM request headers.</param>
    /// <param name="licenceUrl">The license URL.</param>
    /// <param name="pssh">The PSSH payload.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>The decryption key string.</returns>
    public async Task<string> GetDecryptionKeyCdm(Dictionary<string, string> drmHeaders, string licenceUrl,
        string pssh, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling GetDecryptionKeyCDM");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] resp1 = await PostData(licenceUrl, drmHeaders, [0x08, 0x04]);
            string certDataB64 = Convert.ToBase64String(resp1);
            CDMApi cdm = new();
            byte[]? challenge = cdm.GetChallenge(pssh, certDataB64) ??
                                throw new Exception("Failed to get challenge from CDM");
            cancellationToken.ThrowIfCancellationRequested();
            byte[] resp2 = await PostData(licenceUrl, drmHeaders, challenge);
            string licenseB64 = Convert.ToBase64String(resp2);
            Log.Debug("resp1: {Resp1}", resp1);
            Log.Debug("certDataB64: {CertDataB64}", certDataB64);
            Log.Debug("challenge: {Challenge}", challenge);
            Log.Debug("resp2: {Resp2}", resp2);
            Log.Debug("licenseB64: {LicenseB64}", licenseB64);
            cdm.ProvideLicense(licenseB64);
            List<ContentKey> keys = cdm.GetKeys();
            if (keys.Count > 0)
            {
                Log.Debug("GetDecryptionKeyCDM Key: {ContentKey}", keys[0]);
                return keys[0].ToString();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return string.Empty;
    }


    private async Task<string?> BuildHeaderAndExecuteRequests(Dictionary<string, string> getParams, string endpoint,
        HttpClient client, CancellationToken cancellationToken = default)
    {
        Log.Debug("Calling BuildHeaderAndExecuteRequests");
        cancellationToken.ThrowIfCancellationRequested();

        using HttpResponseMessage response = await SendWithRetryAsync(
            () => BuildHttpRequestMessage(getParams, endpoint),
            client,
            $"BuildHeaderAndExecuteRequests {endpoint}",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        Log.Debug(body);

        return body;
    }

    private static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout ||
        statusCode == HttpStatusCode.TooManyRequests ||
        (int)statusCode >= 500;

    private static bool IsTransientException(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or IOException or SocketException;

    private static TimeSpan GetRetryDelay(int attempt, int baseDelayMs, int maxDelayMs)
    {
        double backoffMs = Math.Min(maxDelayMs, baseDelayMs * Math.Pow(2, attempt - 1));
        double jitterFactor = 0.5 + Random.Shared.NextDouble();
        return TimeSpan.FromMilliseconds(backoffMs * jitterFactor);
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(Func<Task<HttpRequestMessage>> requestFactory,
        HttpClient client,
        string operationName,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; attempt <= Constants.ApiRetryMaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using HttpRequestMessage request = await requestFactory();
            try
            {
                HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
                if (!IsTransientStatusCode(response.StatusCode) || attempt == Constants.ApiRetryMaxAttempts)
                {
                    return response;
                }

                Log.Warning(
                    "Transient API response for {Operation}. StatusCode={StatusCode}. Attempt {Attempt}/{MaxAttempts}.",
                    operationName,
                    response.StatusCode,
                    attempt,
                    Constants.ApiRetryMaxAttempts);
                response.Dispose();
            }
            catch (Exception ex) when (
                IsTransientException(ex) &&
                attempt < Constants.ApiRetryMaxAttempts &&
                !cancellationToken.IsCancellationRequested)
            {
                Log.Warning(ex,
                    "Transient API exception for {Operation}. Attempt {Attempt}/{MaxAttempts}.",
                    operationName,
                    attempt,
                    Constants.ApiRetryMaxAttempts);
            }

            TimeSpan delay = GetRetryDelay(attempt, Constants.ApiRetryBaseDelayMs, Constants.ApiRetryMaxDelayMs);
            await Task.Delay(delay, cancellationToken);
        }

        throw new Exception($"Retry attempts exhausted for {operationName}");
    }


    private Task<HttpRequestMessage> BuildHttpRequestMessage(Dictionary<string, string> getParams,
        string endpoint)
    {
        Log.Debug("Calling BuildHttpRequestMessage");

        string queryParams = "?" + string.Join("&", getParams.Select(kvp => $"{kvp.Key}={kvp.Value}"));

        Dictionary<string, string> headers = GetDynamicHeaders($"/api2/v2{endpoint}", queryParams);

        HttpRequestMessage request = new(HttpMethod.Get, $"{Constants.ApiUrl}{endpoint}{queryParams}");

        Log.Debug($"Full request URL: {Constants.ApiUrl}{endpoint}{queryParams}");

        foreach (KeyValuePair<string, string> keyValuePair in headers)
        {
            request.Headers.Add(keyValuePair.Key, keyValuePair.Value);
        }

        return Task.FromResult(request);
    }

    private static double? ParseDurationSeconds(string? iso8601Duration)
    {
        if (string.IsNullOrWhiteSpace(iso8601Duration))
        {
            return null;
        }

        try
        {
            TimeSpan duration = XmlConvert.ToTimeSpan(iso8601Duration);
            return duration.TotalSeconds > 0 ? duration.TotalSeconds : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static double ConvertToUnixTimestampWithMicrosecondPrecision(DateTime date)
    {
        DateTime origin = new(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc);
        TimeSpan diff = date.ToUniversalTime() - origin;

        return
            diff.TotalSeconds; // This gives the number of seconds. If you need milliseconds, use diff.TotalMilliseconds
    }

    private static bool IsStringOnlyDigits(string input) => input.All(char.IsDigit);


    private HttpClient GetHttpClient()
    {
        HttpClient client = new();
        if (configService.CurrentConfig.Timeout is > 0)
        {
            client.Timeout = TimeSpan.FromSeconds(configService.CurrentConfig.Timeout.Value);
        }

        return client;
    }

    private static T? DeserializeJson<T>(string? body, JsonSerializerSettings? settings = null)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return default;
        }

        return settings == null
            ? JsonConvert.DeserializeObject<T>(body)
            : JsonConvert.DeserializeObject<T>(body, settings);
    }

    /// <summary>
    ///     Applies DownloadOnlySpecificDates/CustomDate to items the API cannot filter by date (messages).
    ///     "after" keeps items on or after CustomDate; "before" keeps items before it. Unknown dates are kept.
    /// </summary>
    private bool IsOutsideConfiguredDateRange(DateTime? date)
    {
        var config = configService.CurrentConfig;
        if (!config.DownloadOnlySpecificDates || config.CustomDate is not { } customDate || date == null)
        {
            return false;
        }

        DateTime cutoff = customDate.Date;
        DateTime value = date.Value.ToLocalTime();
        return config.DownloadDateSelection == DownloadDateSelection.after ? value < cutoff : value >= cutoff;
    }

    private bool IsMediumDownloadEnabled(string? type, int? durationSeconds)
    {
        if (!IsMediaTypeDownloadEnabled(type))
        {
            return false;
        }

        // Skip short videos when MinVideoDurationSeconds is set; unknown durations are kept
        int minDuration = configService.CurrentConfig.MinVideoDurationSeconds;
        if (minDuration > 0 && type == "video" && durationSeconds is > 0 && durationSeconds < minDuration)
        {
            Log.Debug("Skipping video shorter than {Min}s ({Duration}s)", minDuration, durationSeconds);
            return false;
        }

        return true;
    }

    private bool IsMediaTypeDownloadEnabled(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return true;
        }

        return type switch
        {
            "photo" => configService.CurrentConfig.DownloadImages,
            "video" => configService.CurrentConfig.DownloadVideos,
            "gif" => configService.CurrentConfig.DownloadVideos,
            "audio" => configService.CurrentConfig.DownloadAudios,
            _ => true
        };
    }

    private static string? ResolveMediaType(string? type) =>
        type switch
        {
            "photo" => "Images",
            "video" => "Videos",
            "gif" => "Videos",
            "audio" => "Audios",
            _ => null
        };

    private static bool TryGetDrmInfo(Files? files, out string manifestDash, out string cloudFrontPolicy,
        out string cloudFrontSignature, out string cloudFrontKeyPairId)
    {
        manifestDash = string.Empty;
        cloudFrontPolicy = string.Empty;
        cloudFrontSignature = string.Empty;
        cloudFrontKeyPairId = string.Empty;

        string? dash = files?.Drm?.Manifest?.Dash;
        Dash? signatureDash = files?.Drm?.Signature?.Dash;
        if (string.IsNullOrEmpty(dash) || signatureDash == null)
        {
            return false;
        }

        if (string.IsNullOrEmpty(signatureDash.CloudFrontPolicy) ||
            string.IsNullOrEmpty(signatureDash.CloudFrontSignature) ||
            string.IsNullOrEmpty(signatureDash.CloudFrontKeyPairId))
        {
            return false;
        }

        manifestDash = dash;
        cloudFrontPolicy = signatureDash.CloudFrontPolicy;
        cloudFrontSignature = signatureDash.CloudFrontSignature;
        cloudFrontKeyPairId = signatureDash.CloudFrontKeyPairId;
        return true;
    }

    private long GetCurrentUserIdOrDefault()
    {
        if (authService.CurrentAuth?.UserId == null)
        {
            return long.MinValue;
        }

        return long.TryParse(authService.CurrentAuth.UserId, out long userId) ? userId : long.MinValue;
    }


    /// <summary>
    ///     this one is used during initialization only
    ///     if the config option is not available, then no modifications will be done on the getParams
    /// </summary>
    /// <param name="downloadDateSelection"></param>
    /// <param name="getParams"></param>
    /// <param name="dt"></param>
    private static void UpdateGetParamsForDateSelection(DownloadDateSelection downloadDateSelection,
        ref Dictionary<string, string> getParams, DateTime? dt)
    {
        //if (config.DownloadOnlySpecificDates && dt.HasValue)
        //{
        if (dt.HasValue)
        {
            UpdateGetParamsForDateSelection(
                downloadDateSelection,
                ref getParams,
                ConvertToUnixTimestampWithMicrosecondPrecision(dt.Value)
                    .ToString("0.000000", CultureInfo.InvariantCulture)
            );
        }
        //}
    }

    private static void UpdateGetParamsForDateSelection(DownloadDateSelection downloadDateSelection,
        ref Dictionary<string, string> getParams, string? unixTimeStampInMicrosec)
    {
        if (string.IsNullOrWhiteSpace(unixTimeStampInMicrosec))
        {
            return;
        }

        switch (downloadDateSelection)
        {
            case DownloadDateSelection.before:
                getParams["beforePublishTime"] = unixTimeStampInMicrosec;
                break;
            case DownloadDateSelection.after:
                getParams["order"] = "publish_date_asc";
                getParams["afterPublishTime"] = unixTimeStampInMicrosec;
                break;
        }
    }

    private static int GetLimit(Dictionary<string, string> getParams, int fallback = Constants.ApiPageSize) =>
        getParams.TryGetValue("limit", out string? limitValue) &&
        int.TryParse(limitValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int limit) &&
        limit > 0
            ? limit
            : fallback;

    private static void AdvanceOffsetByLimit(Dictionary<string, string> getParams)
    {
        int currentOffset = 0;
        if (getParams.TryGetValue("offset", out string? offsetValue))
        {
            _ = int.TryParse(offsetValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out currentOffset);
        }

        int nextOffset = currentOffset + GetLimit(getParams);
        getParams["offset"] = nextOffset.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryAdvanceTailMarkerPagination(DownloadDateSelection downloadDateSelection,
        ref Dictionary<string, string> getParams, string? currentTailMarker, string? nextTailMarker, string endpoint)
    {
        if (string.IsNullOrWhiteSpace(nextTailMarker))
        {
            Log.Warning(
                "Received empty tail marker with hasMore=true for {Endpoint}; stopping pagination to avoid repeating the same request.",
                endpoint);
            return false;
        }

        if (string.Equals(currentTailMarker, nextTailMarker, StringComparison.Ordinal))
        {
            Log.Warning(
                "Received unchanged tail marker with hasMore=true for {Endpoint}; stopping pagination to avoid repeating the same request.",
                endpoint);
            return false;
        }

        UpdateGetParamsForDateSelection(downloadDateSelection, ref getParams, nextTailMarker);
        return true;
    }

    private static bool TryUpdateMessageCursor(Dictionary<string, string> getParams,
        List<MessageEntities.ListItem> messages, string endpoint)
    {
        if (messages.Count == 0)
        {
            Log.Warning(
                "Received empty message page with hasMore=true for {Endpoint}; stopping pagination to avoid repeating the same request.",
                endpoint);
            return false;
        }

        getParams["id"] = messages[^1].Id.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private async Task<(Dictionary<string, long> Users, Dictionary<string, DateTime?> ExpirationDates)?> GetAllSubscriptions(Dictionary<string, string> getParams,
        string endpoint, bool includeRestricted)
    {
        if (!HasSignedRequestAuth())
        {
            return null;
        }

        try
        {
            Dictionary<string, long> users = [];
            Dictionary<string, DateTime?> expirationDates = [];

            Log.Debug("Calling GetAllSubscrptions");

            string? body = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient());

            SubscriptionsDtos.SubscriptionsDto? subscriptionsDto =
                DeserializeJson<SubscriptionsDtos.SubscriptionsDto>(body, s_mJsonSerializerSettings);
            SubscriptionEntities.Subscriptions subscriptions = SubscriptionsMapper.FromDto(subscriptionsDto);
            if (subscriptions.HasMore)
            {
                AdvanceOffsetByLimit(getParams);

                while (true)
                {
                    SubscriptionEntities.Subscriptions newSubscriptions;
                    string? loopbody = await BuildHeaderAndExecuteRequests(getParams, endpoint, new HttpClient());

                    if (!string.IsNullOrEmpty(loopbody) && (!loopbody.Contains("[]") || loopbody.Trim() != "[]"))
                    {
                        SubscriptionsDtos.SubscriptionsDto? newSubscriptionsDto =
                            DeserializeJson<SubscriptionsDtos.SubscriptionsDto>(loopbody, s_mJsonSerializerSettings);
                        newSubscriptions = SubscriptionsMapper.FromDto(newSubscriptionsDto);
                    }
                    else
                    {
                        break;
                    }

                    subscriptions.List.AddRange(newSubscriptions.List);
                    if (!newSubscriptions.HasMore)
                    {
                        break;
                    }

                    AdvanceOffsetByLimit(getParams);
                }
            }

            foreach (SubscriptionEntities.ListItem subscription in subscriptions.List)
            {
                if ((!(subscription.IsRestricted ?? false) ||
                     ((subscription.IsRestricted ?? false) && includeRestricted))
                    && !users.ContainsKey(subscription.Username))
                {
                    users.Add(subscription.Username, subscription.Id);
                    expirationDates.Add(subscription.Username, subscription.SubscribedByExpireDate);
                }
            }

            return (users, expirationDates);
        }
        catch (Exception ex)
        {
            ExceptionLoggerHelper.LogException(ex);
        }

        return null;
    }
}
