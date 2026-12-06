using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using OF_DL.CLI;
using OF_DL.Enumerations;
using OF_DL.Helpers;
using OF_DL.Models;
using OF_DL.Models.Config;
using OF_DL.Models.Downloads;
using OF_DL.Models.Entities.Users;
using OF_DL.Services;
using Serilog;
using Spectre.Console;

namespace OF_DL;

public partial class Program(IServiceProvider serviceProvider)
{
    private async Task LoadAuthFromBrowser()
    {
        IAuthService authService = serviceProvider.GetRequiredService<IAuthService>();

        // Show the initial message
        AnsiConsole.MarkupLine("[yellow]Downloading dependencies. Please wait ...[/]");

        // Show instructions based on the environment
        await Task.Delay(5000);
        if (EnvironmentHelper.IsRunningInDocker())
        {
            AnsiConsole.MarkupLine(
                "[yellow]In your web browser, navigate to the port forwarded from your docker container.[/]");
            AnsiConsole.MarkupLine(
                "[yellow]For instance, if your docker run command included \"-p 8080:8080\", open your web browser to \"http://localhost:8080\".[/]");
            AnsiConsole.MarkupLine(
                "[yellow]Once on that webpage, please use it to log in to your OF account. Do not navigate away from the page.[/]");
        }
        else
        {
            AnsiConsole.MarkupLine(
                "[yellow]In the new window that has opened, please log in to your OF account. Do not close the window or tab. Do not navigate away from the page.[/]\n");
            AnsiConsole.MarkupLine(
                "[yellow]If you use this method or encounter other issues while logging in, use one of the legacy authentication methods documented here:[/]");
            AnsiConsole.MarkupLine($"[link]{Constants.LegacyAuthDocumentationUrl}[/]");
        }

        // Load auth from browser using the service
        bool success = await authService.LoadFromBrowserAsync();

        if (!success || authService.CurrentAuth == null)
        {
            AnsiConsole.MarkupLine(
                "\n[red]Authentication failed. Be sure to log into to OF using the new window that opened automatically.[/]");
            AnsiConsole.MarkupLine(
                "[red]The window will close automatically when the authentication process is finished.[/]");
            AnsiConsole.MarkupLine(
                "[red]If the problem persists, you may want to try using a legacy authentication method documented here:[/]\n");
            AnsiConsole.MarkupLine($"[link]{Constants.LegacyAuthDocumentationUrl}[/]");
            AnsiConsole.MarkupLine("[red]Press any key to exit.[/]");
            Log.Error("auth invalid after attempt to get auth from browser");

            Environment.Exit(2);
        }

        await authService.SaveToFileAsync();
    }

    public static async Task Main(string[] args)
    {
        AnsiConsole.Write(new FigletText("vicefix").Color(Color.Red));
        AnsiConsole.Markup($"{Markup.Escape(Constants.Credits)}\n");
        AnsiConsole.Markup($"Repositorio: [link]{Constants.ProjectUrl}[/]\n\n");

        ServiceCollection services = await ConfigureServices(args);
        ServiceProvider serviceProvider = services.BuildServiceProvider();

        Program program = serviceProvider.GetRequiredService<Program>();
        await program.RunAsync();
    }

    private static async Task<ServiceCollection> ConfigureServices(string[] args)
    {
        // Set up dependency injection with LoggingService and ConfigService
        ServiceCollection services = new();
        services.AddSingleton<ILoggingService, LoggingService>();
        services.AddSingleton<IConfigService, ConfigService>();
        ServiceProvider tempServiceProvider = services.BuildServiceProvider();

        ILoggingService loggingService = tempServiceProvider.GetRequiredService<ILoggingService>();
        IConfigService configService = tempServiceProvider.GetRequiredService<IConfigService>();


        if (!await configService.LoadConfigurationAsync(args))
        {
            AnsiConsole.MarkupLine("\n[red]config.conf is not valid, check your syntax![/]\n");
            if (!configService.IsCliNonInteractive)
            {
                AnsiConsole.MarkupLine("[red]Press any key to exit.[/]");
                Console.ReadKey();
            }

            Environment.Exit(3);
        }

        AnsiConsole.Markup("[green]config.conf located successfully!\n[/]");

        // Set up full dependency injection with loaded config
        services = [];
        services.AddSingleton(loggingService);
        services.AddSingleton(configService);
        services.AddSingleton<IAuthService, AuthService>();
        services.AddSingleton<IApiService, ApiService>();
        services.AddSingleton<IDbService, DbService>();
        services.AddSingleton<IDownloadService, DownloadService>();
        services.AddSingleton<IFileNameService, FileNameService>();
        services.AddSingleton<IStartupService, StartupService>();
        services.AddSingleton<IDownloadOrchestrationService, DownloadOrchestrationService>();
        services.AddSingleton<Program>();

        return services;
    }

    private async Task RunAsync()
    {
        IConfigService configService = serviceProvider.GetRequiredService<IConfigService>();
        IAuthService authService = serviceProvider.GetRequiredService<IAuthService>();
        IStartupService startupService = serviceProvider.GetRequiredService<IStartupService>();
        IDownloadOrchestrationService orchestrationService =
            serviceProvider.GetRequiredService<IDownloadOrchestrationService>();

        try
        {
            // Version (no remote update check: this is a personal fork)
            string? localVersion = System.Reflection.Assembly.GetEntryAssembly()?
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion.Split('+')[0];
            AnsiConsole.Markup($"[green]{Markup.Escape(Constants.ProjectName)} v{Markup.Escape(localVersion ?? "?")}\n[/]");

            // Environment validation
            StartupResult startupResult = await startupService.ValidateEnvironmentAsync();
            DisplayStartupResult(startupResult);

            if (!startupResult.IsWindowsVersionValid)
            {
                Console.Write(
                    "This appears to be running on an older version of Windows which is not supported.\n\n");
                Console.Write(
                    "OF-DL requires Windows 10 or higher when being run on Windows. Your reported version is: {0}\n\n",
                    startupResult.OsVersionString);
                if (!configService.CurrentConfig.NonInteractiveMode)
                {
                    Console.Write("Press any key to continue.\n");
                    Console.ReadKey();
                }

                Environment.Exit(1);
            }

            if (!startupResult.FfmpegFound)
            {
                if (!configService.CurrentConfig.NonInteractiveMode)
                {
                    AnsiConsole.Markup(
                        "[red]Cannot locate FFmpeg; please modify config.conf with the correct path. Press any key to exit.[/]");
                    Console.ReadKey();
                }
                else
                {
                    AnsiConsole.Markup(
                        "[red]Cannot locate FFmpeg; please modify config.conf with the correct path.[/]");
                }

                Environment.Exit(4);
            }

            if (!startupResult.FfprobeFound)
            {
                if (!configService.CurrentConfig.NonInteractiveMode)
                {
                    AnsiConsole.Markup(
                        "[red]Cannot locate FFprobe; please modify config.conf with the correct path. Press any key to exit.[/]");
                    Console.ReadKey();
                }
                else
                {
                    AnsiConsole.Markup(
                        "[red]Cannot locate FFprobe; please modify config.conf with the correct path.[/]");
                }

                Environment.Exit(4);
            }

            // Auth flow
            await HandleAuthFlow(authService, configService);

            // Validate cookie string
            authService.ValidateCookieString();

            // rules.json validation
            DisplayRulesJsonResult(startupResult, configService);

            // NonInteractiveMode
            if (configService.CurrentConfig.NonInteractiveMode)
            {
                configService.CurrentConfig.NonInteractiveMode = true;
                Log.Debug("NonInteractiveMode = true");
            }

            // Validate auth via API
            User? validate = await authService.ValidateAuthAsync();
            if (validate == null || (validate.Name == null && validate.Username == null))
            {
                Log.Error("Auth failed");
                authService.CurrentAuth = null;

                if (!configService.CurrentConfig.NonInteractiveMode &&
                    !configService.CurrentConfig.DisableBrowserAuth)
                {
                    await LoadAuthFromBrowser();
                }

                if (authService.CurrentAuth == null)
                {
                    AnsiConsole.MarkupLine(
                        "\n[red]Auth failed. Please try again or use other authentication methods detailed here:[/]\n");
                    AnsiConsole.MarkupLine($"[link]{Constants.LegacyAuthDocumentationUrl}[/]\n");
                    if (!configService.CurrentConfig.NonInteractiveMode)
                    {
                        Console.WriteLine("\nPress any key to exit.");
                        Console.ReadKey();
                    }

                    Environment.Exit(2);
                }
            }

            AnsiConsole.Markup(
                $"[green]Logged In successfully as {(!string.IsNullOrEmpty(validate?.Name) ? validate.Name : "Unknown Name")} {(!string.IsNullOrEmpty(validate?.Username) ? validate.Username : "Unknown Username")}\n[/]");

            // Main download loop
            await DownloadAllData(orchestrationService, configService, startupResult);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Exception caught: {0}\n\nStackTrace: {1}", ex.Message, ex.StackTrace);
            Log.Error("Exception caught: {0}\n\nStackTrace: {1}", ex.Message, ex.StackTrace);
            if (ex.InnerException != null)
            {
                Console.WriteLine("\nInner Exception:");
                Console.WriteLine("Exception caught: {0}\n\nStackTrace: {1}", ex.InnerException.Message,
                    ex.InnerException.StackTrace);
                Log.Error("Inner Exception: {0}\n\nStackTrace: {1}", ex.InnerException.Message,
                    ex.InnerException.StackTrace);
            }

            if (!configService.CurrentConfig.NonInteractiveMode)
            {
                Console.WriteLine("\nPress any key to exit.");
                Console.ReadKey();
            }

            Environment.Exit(5);
        }
    }

    private async Task DownloadAllData(
        IDownloadOrchestrationService orchestrationService,
        IConfigService configService,
        StartupResult startupResult)
    {
        Config config = configService.CurrentConfig;
        SpectreDownloadEventHandler eventHandler = new();

        Log.Debug("Calling DownloadAllData");

        do
        {
            DateTime startTime = DateTime.Now;

            UserListResult userListResult = await orchestrationService.GetAvailableUsersAsync();
            Dictionary<string, long> users = userListResult.Users;
            Dictionary<string, long> lists = userListResult.Lists;

            if (userListResult.IgnoredListError != null)
            {
                AnsiConsole.Markup($"[red]{Markup.Escape(userListResult.IgnoredListError)}\n[/]");
            }

            KeyValuePair<bool, Dictionary<string, long>> hasSelectedUsersKVP;
            if (config.NonInteractiveMode && config.NonInteractiveModePurchasedTab)
            {
                hasSelectedUsersKVP = new KeyValuePair<bool, Dictionary<string, long>>(true,
                    new Dictionary<string, long> { { "PurchasedTab", 0 } });
            }
            else if (config.NonInteractiveMode && string.IsNullOrEmpty(config.NonInteractiveModeListName))
            {
                hasSelectedUsersKVP = new KeyValuePair<bool, Dictionary<string, long>>(true, users);
            }
            else if (config.NonInteractiveMode && !string.IsNullOrEmpty(config.NonInteractiveModeListName))
            {
                ListUserSelectionResult listSelectionResult =
                    await orchestrationService.GetUsersForListAsync(config.NonInteractiveModeListName, users, lists);
                Dictionary<string, long> selectedUsers = listSelectionResult.SelectedUsers;
                hasSelectedUsersKVP = new KeyValuePair<bool, Dictionary<string, long>>(true, selectedUsers);
            }
            else
            {
                (bool isExit, Dictionary<string, long>? selectedUsers) =
                    await HandleUserSelection(users, lists);

                config = configService.CurrentConfig;
                hasSelectedUsersKVP = new KeyValuePair<bool, Dictionary<string, long>>(isExit,
                    selectedUsers ?? []);
            }

            if (hasSelectedUsersKVP.Key &&
                hasSelectedUsersKVP.Value.ContainsKey("SinglePost"))
            {
                await HandleSinglePostDownload(orchestrationService, users, startupResult, eventHandler);
            }
            else if (hasSelectedUsersKVP.Key &&
                     hasSelectedUsersKVP.Value.ContainsKey("PurchasedTab"))
            {
                await orchestrationService.DownloadPurchasedTabAsync(users,
                    startupResult.ClientIdBlobMissing, startupResult.DevicePrivateKeyMissing, eventHandler);

                DateTime endTime = DateTime.Now;
                eventHandler.OnScrapeComplete(endTime - startTime);
            }
            else if (hasSelectedUsersKVP.Key &&
                     hasSelectedUsersKVP.Value.ContainsKey("SingleMessage"))
            {
                await HandleSingleMessageDownload(orchestrationService, users, startupResult, eventHandler);
            }
            else if (hasSelectedUsersKVP.Key &&
                     !hasSelectedUsersKVP.Value.ContainsKey("ConfigChanged"))
            {
                foreach (KeyValuePair<string, long> user in hasSelectedUsersKVP.Value)
                {
                    string path = orchestrationService.ResolveDownloadPath(user.Key);
                    Log.Debug($"Download path: {path}");

                    await orchestrationService.DownloadCreatorContentAsync(
                        user.Key, user.Value, path, users,
                        startupResult.ClientIdBlobMissing, startupResult.DevicePrivateKeyMissing,
                        eventHandler);
                }

                DateTime endTime = DateTime.Now;
                eventHandler.OnScrapeComplete(endTime - startTime);
            }
            else if (hasSelectedUsersKVP.Key &&
                     hasSelectedUsersKVP.Value.ContainsKey("ConfigChanged"))
            {
                // Config was changed, loop will re-read
            }
            else
            {
                break;
            }
        } while (!config.NonInteractiveMode);
    }

    private static async Task HandleSinglePostDownload(
        IDownloadOrchestrationService orchestrationService,
        Dictionary<string, long> users,
        StartupResult startupResult,
        IDownloadEventHandler eventHandler)
    {
        AnsiConsole.Markup(
            "[red]To find an individual post URL, click on the ... at the top right corner of the post and select 'Copy link to post'.\n\nEnter one or more post URLs separated by commas.\n\nTo return to the main menu, enter 'back' or 'exit' when prompted for the URL.\n\n[/]");
        string postUrlInput = AnsiConsole.Prompt(
            new TextPrompt<string>("[red]Please enter post URL(s): [/]")
                .ValidationErrorMessage("[red]Please enter valid post URL(s)[/]")
                .Validate(url =>
                {
                    Log.Debug("Single Post URL input: {UrlInput}", url);
                    if (ShouldExitSingleDownloadPrompt(url))
                    {
                        return ValidationResult.Success();
                    }

                    string[] postUrls = SplitCommaSeparatedUrls(url);
                    if (postUrls.Length > 0 && postUrls.All(TryParseSinglePostUrl))
                    {
                        return ValidationResult.Success();
                    }

                    Log.Error("Post URL input invalid");
                    return ValidationResult.Error("[red]Please enter valid post URL(s)[/]");
                }));

        if (ShouldExitSingleDownloadPrompt(postUrlInput))
        {
            return;
        }

        foreach (string postUrl in SplitCommaSeparatedUrls(postUrlInput))
        {
            Match postMatch = Constants.SinglePostUrlRegex.Match(postUrl);
            long postId = Convert.ToInt64(postMatch.Groups["postId"].Value);
            string username = postMatch.Groups["username"].Value;

            Log.Debug("Single Post ID: {PostId}", postId);
            Log.Debug("Single Post Creator: {Username}", username);

            if (!users.TryGetValue(username, out long userId))
            {
                Log.Error("Creator from post URL not found in loaded users: {Username}", username);
                AnsiConsole.MarkupLine(
                    $"[red]Skipping {Markup.Escape(postUrl)} because creator '{Markup.Escape(username)}' is not in loaded users.[/]");
                continue;
            }

            string path = orchestrationService.ResolveDownloadPath(username);
            Log.Debug("Download path: {Path}", path);

            await orchestrationService.PrepareUserFolderAsync(username, userId, path);
            await orchestrationService.DownloadSinglePostAsync(username, postId, path, users,
                startupResult.ClientIdBlobMissing, startupResult.DevicePrivateKeyMissing, eventHandler);
        }
    }

    private static async Task HandleSingleMessageDownload(
        IDownloadOrchestrationService orchestrationService,
        Dictionary<string, long> users,
        StartupResult startupResult,
        IDownloadEventHandler eventHandler)
    {
        AnsiConsole.Markup(
            "[red]To find an individual message URL, note that you can only do so for PPV messages that you have unlocked. Go the main OnlyFans timeline, click on the Purchased tab, find the relevant message, click on the ... at the top right corner of the message, and select 'Copy link to message'. For all other messages, you cannot scrape them individually, you must scrape all messages from that creator.\n\nEnter one or more paid message URLs separated by commas.\n\nTo return to the main menu, enter 'back' or 'exit' when prompted for the URL.\n\n[/]");
        string messageUrlInput = AnsiConsole.Prompt(
            new TextPrompt<string>("[red]Please enter paid message URL(s): [/]")
                .ValidationErrorMessage("[red]Please enter valid paid message URL(s)[/]")
                .Validate(url =>
                {
                    Log.Debug("Single Paid Message URL input: {UrlInput}", url);
                    if (ShouldExitSingleDownloadPrompt(url))
                    {
                        return ValidationResult.Success();
                    }

                    string[] messageUrls = SplitCommaSeparatedUrls(url);
                    if (messageUrls.Length > 0 && messageUrls.All(TryParseSinglePaidMessageUrl))
                    {
                        return ValidationResult.Success();
                    }

                    Log.Error("Message URL input invalid");
                    return ValidationResult.Error("[red]Please enter valid paid message URL(s)[/]");
                }));

        if (ShouldExitSingleDownloadPrompt(messageUrlInput))
        {
            return;
        }

        foreach (string messageUrl in SplitCommaSeparatedUrls(messageUrlInput))
        {
            Match paidMessageMatch = Constants.SinglePaidMessageUrlRegex.Match(messageUrl);
            long messageId = Convert.ToInt64(paidMessageMatch.Groups["messageId"].Value);
            long userId = Convert.ToInt64(paidMessageMatch.Groups["userId"].Value);

            Log.Debug("Message ID: {MessageId}", messageId);
            Log.Debug("User ID: {UserId}", userId);

            string? username = await orchestrationService.ResolveUsernameAsync(userId);
            Log.Debug("Content creator: {Username}", username);

            if (string.IsNullOrWhiteSpace(username))
            {
                Log.Error("Could not resolve username for user ID: {UserId}", userId);
                AnsiConsole.MarkupLine(
                    $"[red]Skipping {Markup.Escape(messageUrl)} because the creator username could not be resolved.[/]");
                continue;
            }

            Dictionary<string, long> usersForDownload = new(users, StringComparer.Ordinal);
            if (!usersForDownload.ContainsKey(username))
            {
                usersForDownload[username] = userId;
            }

            string path = orchestrationService.ResolveDownloadPath(username);
            Log.Debug("Download path: {Path}", path);

            await orchestrationService.PrepareUserFolderAsync(username, userId, path);
            await orchestrationService.DownloadSinglePaidMessageAsync(username, messageId, path, usersForDownload,
                startupResult.ClientIdBlobMissing, startupResult.DevicePrivateKeyMissing, eventHandler);
        }
    }

    private static bool ShouldExitSingleDownloadPrompt(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return true;
        }

        return string.Equals(input.Trim(), "back", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(input.Trim(), "exit", StringComparison.OrdinalIgnoreCase);
    }

    private static string[] SplitCommaSeparatedUrls(string input) =>
        input.Split(',', StringSplitOptions.TrimEntries);

    private static bool TryParseSinglePostUrl(string url) =>
        Constants.SinglePostUrlRegex.IsMatch(url);

    private static bool TryParseSinglePaidMessageUrl(string url) =>
        Constants.SinglePaidMessageUrlRegex.IsMatch(url);

    public async Task<(bool IsExit, Dictionary<string, long>? selectedUsers)> HandleUserSelection(
        Dictionary<string, long> users, Dictionary<string, long> lists)
    {
        IConfigService configService = serviceProvider.GetRequiredService<IConfigService>();
        IAuthService authService = serviceProvider.GetRequiredService<IAuthService>();
        IApiService apiService = serviceProvider.GetRequiredService<IApiService>();
        ILoggingService loggingService = serviceProvider.GetRequiredService<ILoggingService>();

        bool hasSelectedUsers = false;
        Dictionary<string, long> selectedUsers = [];
        Config currentConfig = configService.CurrentConfig;

        while (!hasSelectedUsers)
        {
            List<string> mainMenuOptions = GetMainMenuOptions(lists);

            string mainMenuSelection = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title(
                        "[red]Select Accounts to Scrape | Select All = All Accounts | List = Download content from users on List | Custom = Specific Account(s)[/]")
                    .AddChoices(mainMenuOptions)
            );

            switch (mainMenuSelection)
            {
                case "[red]Select All[/]":
                    selectedUsers = users;
                    hasSelectedUsers = true;
                    break;
                case "[red]List[/]":
                    while (true)
                    {
                        MultiSelectionPrompt<string> listSelectionPrompt = new()
                        {
                            Title = "[red]Select List[/]", PageSize = 10
                        };
                        listSelectionPrompt.AddChoice("[red]Go Back[/]");
                        foreach (string key in lists.Keys.Select(k => $"[red]{k}[/]").ToList())
                        {
                            listSelectionPrompt.AddChoice(key);
                        }

                        List<string> listSelection = AnsiConsole.Prompt(listSelectionPrompt);

                        if (listSelection.Contains("[red]Go Back[/]"))
                        {
                            break;
                        }

                        hasSelectedUsers = true;
                        List<string> listUsernames = [];
                        foreach (string item in listSelection)
                        {
                            long listId = lists[item.Replace("[red]", "").Replace("[/]", "")];
                            List<string> usernames = await apiService.GetListUsers($"/lists/{listId}/users") ?? [];
                            listUsernames.AddRange(usernames);
                        }

                        selectedUsers = users.Where(x => listUsernames.Contains($"{x.Key}"))
                            .ToDictionary(x => x.Key, x => x.Value);
                        AnsiConsole.Markup($"[red]Downloading from List(s): {string.Join(", ", listSelection)}[/]");
                        break;
                    }

                    break;
                case "[red]Custom[/]":
                    while (true)
                    {
                        MultiSelectionPrompt<string> selectedNamesPrompt = new();
                        selectedNamesPrompt.MoreChoicesText("[grey](Move up and down to reveal more choices)[/]");
                        selectedNamesPrompt.InstructionsText(
                            "[grey](Press <space> to select, <enter> to accept)[/]\n[grey](Press A-Z to easily navigate the list)[/]");
                        selectedNamesPrompt.Title("[red]Select users[/]");
                        selectedNamesPrompt.PageSize(10);
                        selectedNamesPrompt.AddChoice("[red]Go Back[/]");
                        foreach (string key in users.Keys.OrderBy(k => k).Select(k => $"[red]{k}[/]").ToList())
                        {
                            selectedNamesPrompt.AddChoice(key);
                        }

                        List<string> userSelection = AnsiConsole.Prompt(selectedNamesPrompt);
                        if (userSelection.Contains("[red]Go Back[/]"))
                        {
                            break;
                        }

                        hasSelectedUsers = true;
                        selectedUsers = users.Where(x => userSelection.Contains($"[red]{x.Key}[/]"))
                            .ToDictionary(x => x.Key, x => x.Value);
                        break;
                    }

                    break;
                case "[red]Download Individual Post(s)[/]":
                    return (true, new Dictionary<string, long> { { "SinglePost", 0 } });
                case "[red]Download Individual Paid Message(s)[/]":
                    return (true, new Dictionary<string, long> { { "SingleMessage", 0 } });
                case "[red]Download Purchased Tab[/]":
                    return (true, new Dictionary<string, long> { { "PurchasedTab", 0 } });
                case "[red]Edit config.conf[/]":
                    while (true)
                    {
                        List<(string Name, bool Value)> toggleableProps = configService.GetToggleableProperties();
                        List<(string choice, bool isSelected)> choices = [("[red]Go Back[/]", false)];
                        foreach ((string name, bool value) in toggleableProps)
                        {
                            choices.Add(($"[red]{name}[/]", value));
                        }

                        MultiSelectionPrompt<string> multiSelectionPrompt = new MultiSelectionPrompt<string>()
                            .Title("[red]Edit config.conf[/]")
                            .PageSize(25);

                        foreach ((string choice, bool isSelected) choice in choices)
                        {
                            multiSelectionPrompt.AddChoices(choice.choice, selectionItem =>
                            {
                                if (choice.isSelected)
                                {
                                    selectionItem.Select();
                                }
                            });
                        }

                        List<string> configOptions = AnsiConsole.Prompt(multiSelectionPrompt);

                        if (configOptions.Contains("[red]Go Back[/]"))
                        {
                            break;
                        }

                        // Extract plain names from selections
                        List<string> selectedNames =
                            [.. configOptions.Select(o => o.Replace("[red]", "").Replace("[/]", ""))];

                        bool configChanged = configService.ApplyToggleableSelections(selectedNames);
                        await configService.SaveConfigurationAsync();
                        currentConfig = configService.CurrentConfig;

                        if (configChanged)
                        {
                            return (true, new Dictionary<string, long> { { "ConfigChanged", 0 } });
                        }

                        break;
                    }

                    break;
                case "[red]Change logging level[/]":
                    while (true)
                    {
                        List<(string choice, bool isSelected)> choices = [("[red]Go Back[/]", false)];

                        foreach (string name in typeof(LoggingLevel).GetEnumNames())
                        {
                            string itemLabel = $"[red]{name}[/]";
                            choices.Add(new ValueTuple<string, bool>(itemLabel,
                                name == loggingService.GetCurrentLoggingLevel().ToString()));
                        }

                        SelectionPrompt<string> selectionPrompt = new SelectionPrompt<string>()
                            .Title("[red]Select logging level[/]")
                            .PageSize(25);

                        foreach ((string choice, bool isSelected) choice in choices)
                        {
                            selectionPrompt.AddChoice(choice.choice);
                        }

                        string levelOption = AnsiConsole.Prompt(selectionPrompt);

                        if (levelOption.Contains("[red]Go Back[/]"))
                        {
                            break;
                        }

                        levelOption = levelOption.Replace("[red]", "").Replace("[/]", "");
                        LoggingLevel newLogLevel =
                            Enum.Parse<LoggingLevel>(levelOption, true);

                        Log.Debug("Logging level changed to: {LevelOption}", levelOption);

                        Config newConfig = currentConfig;
                        newConfig.LoggingLevel = newLogLevel;
                        currentConfig = newConfig;

                        configService.UpdateConfig(newConfig);
                        await configService.SaveConfigurationAsync();

                        break;
                    }

                    break;
                case "[red]Logout and Exit[/]":
                    authService.Logout();
                    return (false, null);
                case "[red]Exit[/]":
                    return (false, null);
            }
        }

        return (true, selectedUsers);
    }

    private static List<string> GetMainMenuOptions(Dictionary<string, long> lists)
    {
        if (lists.Count > 0)
        {
            return
            [
                "[red]Select All[/]",
                "[red]List[/]",
                "[red]Custom[/]",
                "[red]Download Individual Post(s)[/]",
                "[red]Download Individual Paid Message(s)[/]",
                "[red]Download Purchased Tab[/]",
                "[red]Edit config.conf[/]",
                "[red]Change logging level[/]",
                "[red]Logout and Exit[/]",
                "[red]Exit[/]"
            ];
        }

        return
        [
            "[red]Select All[/]",
            "[red]Custom[/]",
            "[red]Download Individual Post(s)[/]",
            "[red]Download Individual Paid Message(s)[/]",
            "[red]Download Purchased Tab[/]",
            "[red]Edit config.conf[/]",
            "[red]Change logging level[/]",
            "[red]Logout and Exit[/]",
            "[red]Exit[/]"
        ];
    }

    private async Task HandleAuthFlow(IAuthService authService, IConfigService configService)
    {
        if (await authService.LoadFromFileAsync())
        {
            AnsiConsole.Markup("[green]auth.json located successfully!\n[/]");

            // The release package ships an empty auth.json template: explain instead of failing later
            Auth? auth = authService.CurrentAuth;
            if (string.IsNullOrWhiteSpace(auth?.UserId) || string.IsNullOrWhiteSpace(auth.UserAgent) ||
                string.IsNullOrWhiteSpace(auth.XBc) || string.IsNullOrWhiteSpace(auth.Cookie))
            {
                AnsiConsole.MarkupLine(
                    "\n[red]auth.json esta vacio o incompleto. Rellena USER_ID, USER_AGENT, X_BC y COOKIE (ver LEEME.txt, paso 2).[/]");
                if (!configService.CurrentConfig.NonInteractiveMode)
                {
                    AnsiConsole.MarkupLine("[red]Pulsa cualquier tecla para salir.[/]");
                    try
                    {
                        Console.ReadKey();
                    }
                    catch (InvalidOperationException)
                    {
                        // No interactive console (input redirected)
                    }
                }

                Environment.Exit(2);
            }
        }
        else if (File.Exists("auth.json"))
        {
            Log.Information("Auth file found but could not be deserialized");

            if (configService.CurrentConfig.NonInteractiveMode)
            {
                AnsiConsole.MarkupLine(
                    "\n[red]auth.json has invalid JSON syntax. The file can be generated automatically when OF-DL is run in the standard, interactive mode.[/]\n");
                AnsiConsole.MarkupLine(
                    "[red]You may also want to try using the browser extension which is documented here:[/]\n");
                AnsiConsole.MarkupLine($"[link]{Constants.LegacyAuthDocumentationUrl}[/]");
                Environment.Exit(2);
            }

            if (!configService.CurrentConfig.DisableBrowserAuth)
            {
                await LoadAuthFromBrowser();
            }
            else
            {
                ShowAuthMissingError(configService.CurrentConfig.NonInteractiveMode);
            }
        }
        else
        {
            if (configService.CurrentConfig.NonInteractiveMode)
            {
                ShowAuthMissingError(configService.CurrentConfig.NonInteractiveMode);
            }
            else if (!configService.CurrentConfig.DisableBrowserAuth)
            {
                await LoadAuthFromBrowser();
            }
            else
            {
                ShowAuthMissingError(configService.CurrentConfig.NonInteractiveMode);
            }
        }
    }

    private static void ShowAuthMissingError(bool nonInteractiveMode)
    {
        AnsiConsole.MarkupLine(
            "\n[red]auth.json is missing. The file can be generated automatically when OF-DL is run in the standard, interactive mode.[/]\n");
        AnsiConsole.MarkupLine(
            "[red]You may also want to try using the browser extension which is documented here:[/]\n");
        AnsiConsole.MarkupLine($"[link]{Constants.LegacyAuthDocumentationUrl}[/]");

        if (!nonInteractiveMode)
        {
            AnsiConsole.MarkupLine("[red]Press any key to exit.[/]");
            Console.ReadKey();
        }

        Environment.Exit(2);
    }

    private static void DisplayStartupResult(StartupResult result)
    {
        // OS
        if (result is { IsWindowsVersionValid: true, OsVersionString: not null } &&
            EnvironmentHelper.IsRunningOnWindows())
        {
            AnsiConsole.Markup("[green]Valid version of Windows found.\n[/]");
        }

        // FFmpeg
        if (result.FfmpegFound)
        {
            AnsiConsole.Markup(
                result is { FfmpegPathAutoDetected: true, FfmpegPath: not null }
                    ? $"[green]FFmpeg located successfully. Path auto-detected: {Markup.Escape(result.FfmpegPath)}\n[/]"
                    : "[green]FFmpeg located successfully\n[/]");

            AnsiConsole.Markup(result.FfmpegVersion != null
                ? $"[green]ffmpeg version detected as {Markup.Escape(result.FfmpegVersion)}[/]\n"
                : "[yellow]ffmpeg version could not be parsed[/]\n");
        }

        // FFprobe
        if (result.FfprobeFound)
        {
            AnsiConsole.Markup(
                result is { FfprobePathAutoDetected: true, FfprobePath: not null }
                    ? $"[green]FFprobe located successfully. Path auto-detected: {Markup.Escape(result.FfprobePath)}\n[/]"
                    : "[green]FFprobe located successfully\n[/]");

            AnsiConsole.Markup(result.FfprobeVersion != null
                ? $"[green]FFprobe version detected as {Markup.Escape(result.FfprobeVersion)}[/]\n"
                : "[yellow]FFprobe version could not be parsed[/]\n");
        }

        // Widevine
        if (!result.ClientIdBlobMissing)
        {
            AnsiConsole.Markup("[green]device_client_id_blob located successfully![/]\n");
        }

        if (!result.DevicePrivateKeyMissing)
        {
            AnsiConsole.Markup("[green]device_private_key located successfully![/]\n");
        }

        if (result.ClientIdBlobMissing || result.DevicePrivateKeyMissing)
        {
            AnsiConsole.Markup(
                "[yellow]device_client_id_blob and/or device_private_key missing, an external service will be used instead for DRM protected videos\n[/]");
        }
    }

    private static void DisplayRulesJsonResult(StartupResult result, IConfigService configService)
    {
        if (result.RulesJsonExists)
        {
            if (result.RulesJsonValid)
            {
                AnsiConsole.Markup("[green]rules.json located successfully!\n[/]");
            }
            else
            {
                AnsiConsole.MarkupLine("\n[red]rules.json is not valid, check your JSON syntax![/]\n");
                AnsiConsole.MarkupLine("[red]Please ensure you are using the latest version of the software.[/]\n");
                Log.Error("rules.json processing failed: {Error}", result.RulesJsonError);

                if (!configService.CurrentConfig.NonInteractiveMode)
                {
                    AnsiConsole.MarkupLine("[red]Press any key to exit.[/]");
                    Console.ReadKey();
                }

                Environment.Exit(2);
            }
        }
    }
}
