using Newtonsoft.Json.Linq;
using OF_DL.Enumerations;
using OF_DL.Models.Config;
using OF_DL.Models.Downloads;
using Serilog;
using PostEntities = OF_DL.Models.Entities.Posts;
using PurchasedEntities = OF_DL.Models.Entities.Purchased;
using UserEntities = OF_DL.Models.Entities.Users;

namespace OF_DL.Services;

public class DownloadOrchestrationService(
    IApiService apiService,
    IConfigService configService,
    IDownloadService downloadService,
    IDbService dbService) : IDownloadOrchestrationService
{
    /// <summary>
    /// Gets the list of paid post media IDs to avoid duplicates.
    /// </summary>
    public List<long> PaidPostIds { get; } = [];

    /// <summary>
    /// Retrieves the available users and lists based on the current configuration.
    /// </summary>
    /// <returns>A result containing users, lists, and any errors.</returns>
    public async Task<UserListResult> GetAvailableUsersAsync()
    {
        UserListResult result = new();
        Config config = configService.CurrentConfig;

        (Dictionary<string, long> Users, Dictionary<string, DateTime?> ExpirationDates)? activeSubs =
            await apiService.GetActiveSubscriptions("/subscriptions/subscribes",
                config.IncludeRestrictedSubscriptions);

        if (activeSubs != null)
        {
            Log.Debug("Subscriptions: ");
            foreach (KeyValuePair<string, long> activeSub in activeSubs.Value.Users)
            {
                if (!result.Users.ContainsKey(activeSub.Key))
                {
                    result.Users.Add(activeSub.Key, activeSub.Value);
                    Log.Debug($"Name: {activeSub.Key} ID: {activeSub.Value}");
                }
            }

            foreach (KeyValuePair<string, DateTime?> expDate in activeSubs.Value.ExpirationDates)
            {
                result.ExpirationDates.TryAdd(expDate.Key, expDate.Value);
            }
        }
        else
        {
            Log.Error("Couldn't get active subscriptions. Received null response.");
        }


        if (config.IncludeExpiredSubscriptions)
        {
            Log.Debug("Inactive Subscriptions: ");
            (Dictionary<string, long> Users, Dictionary<string, DateTime?> ExpirationDates)? expiredSubs =
                await apiService.GetExpiredSubscriptions("/subscriptions/subscribes",
                    config.IncludeRestrictedSubscriptions);

            if (expiredSubs != null)
            {
                foreach (KeyValuePair<string, long> expiredSub in expiredSubs.Value.Users.Where(expiredSub =>
                             !result.Users.ContainsKey(expiredSub.Key)))
                {
                    result.Users.Add(expiredSub.Key, expiredSub.Value);
                    Log.Debug("Name: {ExpiredSubKey} ID: {ExpiredSubValue}", expiredSub.Key, expiredSub.Value);
                }

                foreach (KeyValuePair<string, DateTime?> expDate in expiredSubs.Value.ExpirationDates
                             .Where(expDate => !result.ExpirationDates.ContainsKey(expDate.Key)))
                {
                    result.ExpirationDates.Add(expDate.Key, expDate.Value);
                }
            }
            else
            {
                Log.Error("Couldn't get expired subscriptions. Received null response.");
            }
        }

        result.Lists = await apiService.GetLists("/lists") ?? [];

        // Remove users from the list if they are in the ignored list
        if (!string.IsNullOrEmpty(config.IgnoredUsersListName))
        {
            if (!result.Lists.TryGetValue(config.IgnoredUsersListName, out long ignoredUsersListId))
            {
                result.IgnoredListError = $"Ignored users list '{config.IgnoredUsersListName}' not found";
                Log.Error(result.IgnoredListError);
            }
            else
            {
                List<string> ignoredUsernames =
                    await apiService.GetListUsers($"/lists/{ignoredUsersListId}/users") ?? [];
                result.Users = result.Users.Where(x => !ignoredUsernames.Contains(x.Key))
                    .ToDictionary(x => x.Key, x => x.Value);
                result.ExpirationDates = result.ExpirationDates.Where(x => !ignoredUsernames.Contains(x.Key))
                    .ToDictionary(x => x.Key, x => x.Value);
            }
        }

        await dbService.CreateUsersDb(result.Users);
        return result;
    }

    /// <summary>
    /// Retrieves the user's lists only.
    /// </summary>
    /// <returns>A dictionary of list names to list IDs.</returns>
    public async Task<Dictionary<string, long>> GetUserListsAsync() =>
        await apiService.GetLists("/lists") ?? [];

    /// <summary>
    /// Resolves the users that belong to a specific list.
    /// </summary>
    /// <param name="listName">The list name.</param>
    /// <param name="allUsers">All available users.</param>
    /// <param name="lists">Known lists keyed by name.</param>
    /// <returns>The users that belong to the list.</returns>
    public async Task<ListUserSelectionResult> GetUsersForListAsync(
        string listName, Dictionary<string, long> allUsers, Dictionary<string, long> lists)
    {
        ListUserSelectionResult result = new();
        long listId = lists[listName];
        List<string> listUsernames = await apiService.GetListUsers($"/lists/{listId}/users") ?? [];
        HashSet<string> listUsernamesSet = listUsernames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> allUsernamesSet = allUsers.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        result.SelectedUsers = allUsers
            .Where(x => listUsernamesSet.Contains(x.Key))
            .ToDictionary(x => x.Key, x => x.Value);

        result.UnavailableUsernames =
        [
            .. listUsernames
                .Where(username => !allUsernamesSet.Contains(username))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(username => username, StringComparer.OrdinalIgnoreCase)
        ];

        return result;
    }

    /// <summary>
    /// Resolves the download path for a username based on configuration.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <returns>The resolved download path.</returns>
    public string ResolveDownloadPath(string username) =>
        !string.IsNullOrEmpty(configService.CurrentConfig.DownloadPath)
            ? Path.Combine(configService.CurrentConfig.DownloadPath, username)
            : $"__user_data__/sites/OnlyFans/{username}";

    /// <summary>
    /// Ensures the user folder and metadata database exist.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    public async Task PrepareUserFolderAsync(string username, long userId, string path)
    {
        await dbService.CheckUsername(new KeyValuePair<string, long>(username, userId), path);

        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
            Log.Debug($"Created folder for {username}");
        }

        await dbService.CreateDb(path);
    }

    /// <summary>
    /// Downloads all configured content types for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="userId">The creator user ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="eventHandler">Download event handler.</param>
    /// <returns>Counts of downloaded items per content type.</returns>
    public async Task<CreatorDownloadResult> DownloadCreatorContentAsync(
        string username, long userId, string path,
        Dictionary<string, long> users,
        bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        IDownloadEventHandler eventHandler)
    {
        Config config = configService.CurrentConfig;
        CreatorDownloadResult counts = new();

        eventHandler.OnUserStarting(username);
        Log.Debug($"Scraping Data for {username}");

        eventHandler.CancellationToken.ThrowIfCancellationRequested();
        await PrepareUserFolderAsync(username, userId, path);

        if (config.DownloadAvatarHeaderPhoto)
        {
            eventHandler.CancellationToken.ThrowIfCancellationRequested();
            UserEntities.User? userInfo =
                await apiService.GetUserInfo($"/users/{username}", eventHandler.CancellationToken);
            if (userInfo != null)
            {
                await downloadService.DownloadAvatarHeader(userInfo.Avatar, userInfo.Header, path, username,
                    eventHandler.CancellationToken);
            }
        }

        if (config.DownloadPaidPosts)
        {
            counts.PaidPostCount = await DownloadContentTypeAsync("Paid Posts",
                async statusReporter =>
                    await apiService.GetPaidPosts("/posts/paid/post", path, username, PaidPostIds, statusReporter,
                        eventHandler.CancellationToken),
                posts => posts.PaidPosts.Count,
                posts => posts.PaidPostObjects.Count,
                posts => [.. posts.PaidPosts.Values],
                async (posts, reporter) => await downloadService.DownloadPaidPosts(username, userId, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, posts, reporter),
                eventHandler);
        }

        if (config.DownloadPosts)
        {
            eventHandler.OnMessage(
                "Getting Posts (this may take a long time, depending on the number of Posts the creator has)");
            Log.Debug("Calling DownloadFreePosts - {Username}", username);

            counts.PostCount = await DownloadContentTypeAsync("Posts",
                async statusReporter =>
                    await apiService.GetPosts($"/users/{userId}/posts", path, PaidPostIds, statusReporter,
                        eventHandler.CancellationToken),
                posts => posts.Posts.Count,
                posts => posts.PostObjects.Count,
                posts => [.. posts.Posts.Values],
                async (posts, reporter) => await downloadService.DownloadFreePosts(username, userId, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, posts, reporter),
                eventHandler);
        }

        if (config.DownloadArchived)
        {
            counts.ArchivedCount = await DownloadContentTypeAsync("Archived Posts",
                async statusReporter =>
                    await apiService.GetArchived($"/users/{userId}/posts", path, statusReporter,
                        eventHandler.CancellationToken),
                archived => archived.ArchivedPosts.Count,
                archived => archived.ArchivedPostObjects.Count,
                archived => [.. archived.ArchivedPosts.Values],
                async (archived, reporter) => await downloadService.DownloadArchived(username, userId, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, archived, reporter),
                eventHandler);
        }

        if (config.DownloadStreams)
        {
            counts.StreamsCount = await DownloadContentTypeAsync("Streams",
                async statusReporter =>
                    await apiService.GetStreams($"/users/{userId}/posts/streams", path, PaidPostIds, statusReporter,
                        eventHandler.CancellationToken),
                streams => streams.Streams.Count,
                streams => streams.StreamObjects.Count,
                streams => [.. streams.Streams.Values],
                async (streams, reporter) => await downloadService.DownloadStreams(username, userId, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, streams, reporter),
                eventHandler);
        }

        if (config.DownloadStories)
        {
            eventHandler.CancellationToken.ThrowIfCancellationRequested();
            eventHandler.OnMessage("Getting Stories");
            Dictionary<long, string>? tempStories = await apiService.GetMedia(MediaType.Stories,
                $"/users/{userId}/stories", null, path, eventHandler.CancellationToken);

            if (tempStories is { Count: > 0 })
            {
                eventHandler.OnContentFound("Stories", tempStories.Count, tempStories.Count);

                long totalSize = config.ShowScrapeSize
                    ? await downloadService.CalculateTotalFileSize([.. tempStories.Values],
                        eventHandler.CancellationToken)
                    : tempStories.Count;

                DownloadResult result = await eventHandler.WithProgressAsync(
                    $"Downloading {tempStories.Count} stories", totalSize, config.ShowScrapeSize,
                    async reporter => await downloadService.DownloadStories(username, userId, path,
                        [.. PaidPostIds], reporter));

                eventHandler.OnDownloadComplete("Stories", result);
                counts.StoriesCount = result.TotalCount;
            }
            else
            {
                eventHandler.OnNoContentFound("Stories");
            }
        }

        if (config.DownloadHighlights)
        {
            eventHandler.CancellationToken.ThrowIfCancellationRequested();
            eventHandler.OnMessage("Getting Highlights");
            Dictionary<long, string>? tempHighlights = await apiService.GetMedia(MediaType.Highlights,
                $"/users/{userId}/stories/highlights", null, path, eventHandler.CancellationToken);

            if (tempHighlights is { Count: > 0 })
            {
                eventHandler.OnContentFound("Highlights", tempHighlights.Count, tempHighlights.Count);

                long totalSize = config.ShowScrapeSize
                    ? await downloadService.CalculateTotalFileSize([.. tempHighlights.Values],
                        eventHandler.CancellationToken)
                    : tempHighlights.Count;

                DownloadResult result = await eventHandler.WithProgressAsync(
                    $"Downloading {tempHighlights.Count} highlights", totalSize, config.ShowScrapeSize,
                    async reporter => await downloadService.DownloadHighlights(username, userId, path,
                        [.. PaidPostIds], reporter));

                eventHandler.OnDownloadComplete("Highlights", result);
                counts.HighlightsCount = result.TotalCount;
            }
            else
            {
                eventHandler.OnNoContentFound("Highlights");
            }
        }

        if (config.DownloadMessages)
        {
            counts.MessagesCount = await DownloadContentTypeAsync("Messages",
                async statusReporter =>
                    await apiService.GetMessages($"/chats/{userId}/messages", path, statusReporter,
                        eventHandler.CancellationToken),
                messages => messages.Messages.Count,
                messages => messages.MessageObjects.Count,
                messages => [.. messages.Messages.Values],
                async (messages, reporter) => await downloadService.DownloadMessages(username, userId, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, messages, reporter),
                eventHandler);
        }

        if (config.DownloadPaidMessages)
        {
            counts.PaidMessagesCount = await DownloadContentTypeAsync("Paid Messages",
                async statusReporter =>
                    await apiService.GetPaidMessages("/posts/paid/chat", path, username, statusReporter,
                        eventHandler.CancellationToken),
                paidMessages => paidMessages.PaidMessages.Count,
                paidMessages => paidMessages.PaidMessageObjects.Count,
                paidMessages => [.. paidMessages.PaidMessages.Values],
                async (paidMessages, reporter) => await downloadService.DownloadPaidMessages(username, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, paidMessages, reporter),
                eventHandler);
        }

        eventHandler.OnUserComplete(username, counts);
        return counts;
    }

    /// <summary>
    /// Downloads a single post by ID for a creator.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="postId">The post ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="eventHandler">Download event handler.</param>
    public async Task DownloadSinglePostAsync(
        string username, long postId, string path,
        Dictionary<string, long> users,
        bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        IDownloadEventHandler eventHandler)
    {
        Log.Debug($"Calling DownloadSinglePost - {postId}");
        eventHandler.OnMessage("Getting Post");

        PostEntities.SinglePostCollection post =
            await apiService.GetPost($"/posts/{postId}", path, eventHandler.CancellationToken);
        if (post.SinglePosts.Count == 0)
        {
            eventHandler.OnMessage("Couldn't find post");
            Log.Debug("Couldn't find post");
            return;
        }

        Config config = configService.CurrentConfig;
        long totalSize = config.ShowScrapeSize
            ? await downloadService.CalculateTotalFileSize([.. post.SinglePosts.Values],
                eventHandler.CancellationToken)
            : post.SinglePosts.Count;
        int postCount = post.SinglePostObjects.Count;
        string postLabel = postCount == 1 ? "Post" : "Posts";

        DownloadResult result = await eventHandler.WithProgressAsync(
            $"Downloading {post.SinglePosts.Count} media from {postCount} {postLabel.ToLowerInvariant()}", totalSize,
            config.ShowScrapeSize,
            async reporter => await downloadService.DownloadSinglePost(username, path, users,
                clientIdBlobMissing, devicePrivateKeyMissing, post, reporter));

        if (result.NewDownloads > 0)
        {
            eventHandler.OnMessage($"Post {postId} downloaded");
            Log.Debug($"Post {postId} downloaded");
        }
        else
        {
            eventHandler.OnMessage($"Post {postId} already downloaded");
            Log.Debug($"Post {postId} already downloaded");
        }
    }

    /// <summary>
    /// Downloads content from the Purchased tab across creators.
    /// </summary>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="eventHandler">Download event handler.</param>
    public async Task DownloadPurchasedTabAsync(
        Dictionary<string, long> users,
        bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        IDownloadEventHandler eventHandler)
    {
        Config config = configService.CurrentConfig;

        eventHandler.OnMessage("Fetching purchased tab users...");
        eventHandler.CancellationToken.ThrowIfCancellationRequested();

        Dictionary<string, long> purchasedTabUsers =
            await apiService.GetPurchasedTabUsers("/posts/paid/all", users, eventHandler.CancellationToken);

        eventHandler.OnMessage("Checking folders for users in Purchased Tab");
        eventHandler.CancellationToken.ThrowIfCancellationRequested();

        foreach (KeyValuePair<string, long> user in purchasedTabUsers)
        {
            eventHandler.CancellationToken.ThrowIfCancellationRequested();

            string path = ResolveDownloadPath(user.Key);
            Log.Debug($"Download path: {path}");

            await dbService.CheckUsername(user, path);

            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                Log.Debug($"Created folder for {user.Key}");
            }

            await apiService.GetUserInfo($"/users/{user.Key}", eventHandler.CancellationToken);
            await dbService.CreateDb(path);
        }

        string basePath = !string.IsNullOrEmpty(config.DownloadPath)
            ? config.DownloadPath
            : "__user_data__/sites/OnlyFans/";

        Log.Debug($"Download path: {basePath}");

        eventHandler.OnMessage("Fetching purchased tab content...");
        eventHandler.CancellationToken.ThrowIfCancellationRequested();

        List<PurchasedEntities.PurchasedTabCollection> purchasedTabCollections =
            await apiService.GetPurchasedTab("/posts/paid/all", basePath, users, eventHandler.CancellationToken);

        foreach (PurchasedEntities.PurchasedTabCollection purchasedTabCollection in purchasedTabCollections)
        {
            eventHandler.CancellationToken.ThrowIfCancellationRequested();

            eventHandler.OnUserStarting(purchasedTabCollection.Username);
            string path = ResolveDownloadPath(purchasedTabCollection.Username);
            Log.Debug($"Download path: {path}");

            int paidPostCount = 0;
            int paidMessagesCount = 0;

            // Download paid posts
            if (purchasedTabCollection.PaidPosts.PaidPosts.Count > 0)
            {
                eventHandler.OnContentFound("Paid Posts",
                    purchasedTabCollection.PaidPosts.PaidPosts.Count,
                    purchasedTabCollection.PaidPosts.PaidPostObjects.Count);

                long totalSize = config.ShowScrapeSize
                    ? await downloadService.CalculateTotalFileSize(
                        [.. purchasedTabCollection.PaidPosts.PaidPosts.Values], eventHandler.CancellationToken)
                    : purchasedTabCollection.PaidPosts.PaidPosts.Count;

                DownloadResult postResult = await eventHandler.WithProgressAsync(
                    $"Downloading {purchasedTabCollection.PaidPosts.PaidPosts.Count} media from {purchasedTabCollection.PaidPosts.PaidPostObjects.Count} paid posts",
                    totalSize, config.ShowScrapeSize,
                    async reporter => await downloadService.DownloadPaidPostsPurchasedTab(
                        purchasedTabCollection.Username, path, users,
                        clientIdBlobMissing, devicePrivateKeyMissing,
                        purchasedTabCollection.PaidPosts, reporter));

                eventHandler.OnDownloadComplete("Paid Posts", postResult);
                paidPostCount = postResult.TotalCount;
            }
            else
            {
                eventHandler.OnNoContentFound("Paid Posts");
            }

            // Download paid messages
            if (purchasedTabCollection.PaidMessages.PaidMessages.Count > 0)
            {
                eventHandler.OnContentFound("Paid Messages",
                    purchasedTabCollection.PaidMessages.PaidMessages.Count,
                    purchasedTabCollection.PaidMessages.PaidMessageObjects.Count);

                long totalSize = config.ShowScrapeSize
                    ? await downloadService.CalculateTotalFileSize(
                        [.. purchasedTabCollection.PaidMessages.PaidMessages.Values],
                        eventHandler.CancellationToken)
                    : purchasedTabCollection.PaidMessages.PaidMessages.Count;

                DownloadResult msgResult = await eventHandler.WithProgressAsync(
                    $"Downloading {purchasedTabCollection.PaidMessages.PaidMessages.Count} media from {purchasedTabCollection.PaidMessages.PaidMessageObjects.Count} paid messages",
                    totalSize, config.ShowScrapeSize,
                    async reporter => await downloadService.DownloadPaidMessagesPurchasedTab(
                        purchasedTabCollection.Username, path, users,
                        clientIdBlobMissing, devicePrivateKeyMissing,
                        purchasedTabCollection.PaidMessages, reporter));

                eventHandler.OnDownloadComplete("Paid Messages", msgResult);
                paidMessagesCount = msgResult.TotalCount;
            }
            else
            {
                eventHandler.OnNoContentFound("Paid Messages");
            }

            eventHandler.OnPurchasedTabUserComplete(purchasedTabCollection.Username, paidPostCount, paidMessagesCount);
        }
    }

    /// <summary>
    /// Downloads a single paid message by ID.
    /// </summary>
    /// <param name="username">The creator username.</param>
    /// <param name="messageId">The message ID.</param>
    /// <param name="path">The creator folder path.</param>
    /// <param name="users">Known users map.</param>
    /// <param name="clientIdBlobMissing">Whether the CDM client ID blob is missing.</param>
    /// <param name="devicePrivateKeyMissing">Whether the CDM private key is missing.</param>
    /// <param name="eventHandler">Download event handler.</param>
    public async Task DownloadSinglePaidMessageAsync(
        string username, long messageId, string path,
        Dictionary<string, long> users,
        bool clientIdBlobMissing, bool devicePrivateKeyMissing,
        IDownloadEventHandler eventHandler)
    {
        Log.Debug($"Calling DownloadSinglePaidMessage - {username}");
        eventHandler.OnMessage("Getting Paid Message");

        PurchasedEntities.SinglePaidMessageCollection singlePaidMessageCollection =
            await apiService.GetPaidMessage($"/messages/{messageId}", path, eventHandler.CancellationToken);

        if (singlePaidMessageCollection.SingleMessages.Count == 0 &&
            singlePaidMessageCollection.PreviewSingleMessages.Count == 0)
        {
            eventHandler.OnNoContentFound("Paid Messages");
            return;
        }

        Config config = configService.CurrentConfig;
        int messageCount = singlePaidMessageCollection.SingleMessageObjects.Count;
        string messageLabel = messageCount == 1 ? "Paid Message" : "Paid Messages";
        int previewCount = singlePaidMessageCollection.PreviewSingleMessages.Count;
        int paidCount = singlePaidMessageCollection.SingleMessages.Count;
        int totalCount = previewCount + paidCount;

        // Handle mixed paid + preview message media.
        if (previewCount > 0 && paidCount > 0)
        {
            eventHandler.OnContentFound("Paid Messages",
                totalCount,
                singlePaidMessageCollection.SingleMessageObjects.Count);

            List<string> allMessageUrls = [];
            allMessageUrls.AddRange(singlePaidMessageCollection.PreviewSingleMessages.Values);
            allMessageUrls.AddRange(singlePaidMessageCollection.SingleMessages.Values);

            long totalSize = config.ShowScrapeSize
                ? await downloadService.CalculateTotalFileSize(allMessageUrls, eventHandler.CancellationToken)
                : totalCount;

            DownloadResult result = await eventHandler.WithProgressAsync(
                $"Downloading {totalCount} media from {messageCount} {messageLabel} ({paidCount} paid + {previewCount} preview)",
                totalSize, config.ShowScrapeSize,
                async reporter => await downloadService.DownloadSinglePaidMessage(username, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, singlePaidMessageCollection, reporter));

            eventHandler.OnDownloadComplete("Paid Messages", result);
        }
        // Handle preview-only message media.
        else if (previewCount > 0)
        {
            eventHandler.OnContentFound("Preview Paid Messages",
                previewCount,
                singlePaidMessageCollection.SingleMessageObjects.Count);

            long previewSize = config.ShowScrapeSize
                ? await downloadService.CalculateTotalFileSize(
                    [.. singlePaidMessageCollection.PreviewSingleMessages.Values],
                    eventHandler.CancellationToken)
                : previewCount;

            DownloadResult previewResult = await eventHandler.WithProgressAsync(
                $"Downloading {previewCount} preview media from {messageCount} {messageLabel.ToLowerInvariant()}",
                previewSize, config.ShowScrapeSize,
                async reporter => await downloadService.DownloadSinglePaidMessage(username, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, singlePaidMessageCollection, reporter));

            eventHandler.OnDownloadComplete("Paid Messages", previewResult);
        }
        else if (paidCount > 0)
        {
            // Only actual paid messages, no preview
            eventHandler.OnContentFound("Paid Messages",
                paidCount,
                singlePaidMessageCollection.SingleMessageObjects.Count);

            long totalSize = config.ShowScrapeSize
                ? await downloadService.CalculateTotalFileSize(
                    [.. singlePaidMessageCollection.SingleMessages.Values],
                    eventHandler.CancellationToken)
                : paidCount;

            DownloadResult result = await eventHandler.WithProgressAsync(
                $"Downloading {paidCount} paid media from {messageCount} {messageLabel.ToLowerInvariant()}",
                totalSize, config.ShowScrapeSize,
                async reporter => await downloadService.DownloadSinglePaidMessage(username, path, users,
                    clientIdBlobMissing, devicePrivateKeyMissing, singlePaidMessageCollection, reporter));

            eventHandler.OnDownloadComplete("Paid Messages", result);
        }
        else
        {
            eventHandler.OnNoContentFound("Paid Messages");
        }
    }

    /// <summary>
    /// Resolves a username for a user ID, including deleted users.
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>The resolved username or a deleted user placeholder.</returns>
    public async Task<string?> ResolveUsernameAsync(long userId)
    {
        JObject? user = await apiService.GetUserInfoById($"/users/list?x[]={userId}");
        if (user == null)
        {
            return $"Deleted User - {userId}";
        }

        string? username = user[userId.ToString()]?["username"]?.ToString();
        return !string.IsNullOrEmpty(username) ? username : $"Deleted User - {userId}";
    }

    /// <summary>
    ///     Generic helper for the common pattern: fetch with status -> check count -> download with progress.
    /// </summary>
    private async Task<int> DownloadContentTypeAsync<T>(
        string contentType,
        Func<IStatusReporter, Task<T>> fetchData,
        Func<T, int> getMediaCount,
        Func<T, int> getObjectCount,
        Func<T, List<string>?> getUrls,
        Func<T, IProgressReporter, Task<DownloadResult>> downloadData,
        IDownloadEventHandler eventHandler)
    {
        T data = await eventHandler.WithStatusAsync($"Getting {contentType}",
            async statusReporter => await fetchData(statusReporter));

        int mediaCount = getMediaCount(data);
        if (mediaCount <= 0)
        {
            eventHandler.OnNoContentFound(contentType);
            Log.Debug($"Found 0 {contentType}");
            return 0;
        }

        int objectCount = getObjectCount(data);
        eventHandler.OnContentFound(contentType, mediaCount, objectCount);
        Log.Debug("Found {MediaCount} Media from {ObjectCount} {ContentType}", mediaCount, objectCount, contentType);

        Config config = configService.CurrentConfig;
        List<string>? urls = getUrls(data);
        eventHandler.CancellationToken.ThrowIfCancellationRequested();
        long totalSize = config.ShowScrapeSize && urls != null
            ? await downloadService.CalculateTotalFileSize(urls, eventHandler.CancellationToken)
            : mediaCount;
        eventHandler.CancellationToken.ThrowIfCancellationRequested();

        DownloadResult result = await eventHandler.WithProgressAsync(
            $"Downloading {mediaCount} media from {objectCount} {contentType.ToLowerInvariant()}", totalSize,
            config.ShowScrapeSize,
            async reporter => await downloadData(data, reporter));

        eventHandler.OnDownloadComplete(contentType, result);
        Log.Debug(
            $"{contentType} Media Already Downloaded: {result.ExistingDownloads} New {contentType} Media Downloaded: {result.NewDownloads}");

        return result.TotalCount;
    }
}
