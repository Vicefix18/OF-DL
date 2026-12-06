using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OF_DL.Gui.Helpers;
using OF_DL.Models.Config;
using Serilog;

namespace OF_DL.Gui.ViewModels;

public partial class CreatorConfigModalViewModel : ViewModelBase
{
    private readonly Action<bool> _onClose;
    private readonly Func<bool> _isUsernameDuplicate;
    private bool _isNormalizingUsername;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isEditMode;
    [ObservableProperty] private string _originalUsername = string.Empty;
    [ObservableProperty] private string _username = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUsernameError))]
    private string _usernameError = string.Empty;

    [ObservableProperty] private string _paidPostFileNameFormat = string.Empty;
    [ObservableProperty] private string _postFileNameFormat = string.Empty;
    [ObservableProperty] private string _paidMessageFileNameFormat = string.Empty;
    [ObservableProperty] private string _messageFileNameFormat = string.Empty;
    [ObservableProperty] private string _selectedPaidPostVariable = string.Empty;
    [ObservableProperty] private string _selectedPostVariable = string.Empty;
    [ObservableProperty] private string _selectedPaidMessageVariable = string.Empty;
    [ObservableProperty] private string _selectedMessageVariable = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnknownPaidPostVariables))]
    private string _unknownPaidPostVariablesMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnknownPostVariables))]
    private string _unknownPostVariablesMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnknownPaidMessageVariables))]
    private string _unknownPaidMessageVariablesMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnknownMessageVariables))]
    private string _unknownMessageVariablesMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPaidPostFileNameFormatError))]
    private string _paidPostFileNameFormatError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPostFileNameFormatError))]
    private string _postFileNameFormatError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPaidMessageFileNameFormatError))]
    private string _paidMessageFileNameFormatError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessageFileNameFormatError))]
    private string _messageFileNameFormatError = string.Empty;

    public ObservableCollection<string> AvailableUsers { get; }
    public ObservableCollection<string> PaidPostVariables { get; } = [];
    public ObservableCollection<string> PostVariables { get; } = [];
    public ObservableCollection<string> PaidMessageVariables { get; } = [];
    public ObservableCollection<string> MessageVariables { get; } = [];
    public ObservableCollection<FileNameFormatSegmentViewModel> PaidPostSegments { get; } = [];
    public ObservableCollection<FileNameFormatSegmentViewModel> PostSegments { get; } = [];
    public ObservableCollection<FileNameFormatSegmentViewModel> PaidMessageSegments { get; } = [];
    public ObservableCollection<FileNameFormatSegmentViewModel> MessageSegments { get; } = [];

    public bool HasUsernameError => !string.IsNullOrWhiteSpace(UsernameError);
    public bool HasUnknownPaidPostVariables => !string.IsNullOrWhiteSpace(UnknownPaidPostVariablesMessage);
    public bool HasUnknownPostVariables => !string.IsNullOrWhiteSpace(UnknownPostVariablesMessage);
    public bool HasUnknownPaidMessageVariables => !string.IsNullOrWhiteSpace(UnknownPaidMessageVariablesMessage);
    public bool HasUnknownMessageVariables => !string.IsNullOrWhiteSpace(UnknownMessageVariablesMessage);
    public bool HasPaidPostFileNameFormatError => !string.IsNullOrWhiteSpace(PaidPostFileNameFormatError);
    public bool HasPostFileNameFormatError => !string.IsNullOrWhiteSpace(PostFileNameFormatError);
    public bool HasPaidMessageFileNameFormatError => !string.IsNullOrWhiteSpace(PaidMessageFileNameFormatError);
    public bool HasMessageFileNameFormatError => !string.IsNullOrWhiteSpace(MessageFileNameFormatError);

    public string DialogTitle => IsEditMode ? "Edit Creator Config" : "Add Creator Config";

    public CreatorConfigModalViewModel(IEnumerable<string> availableUsers, Action<bool> onClose,
        Func<bool> isUsernameDuplicate)
    {
        AvailableUsers = new ObservableCollection<string>(availableUsers);
        _onClose = onClose;
        _isUsernameDuplicate = isUsernameDuplicate;

        foreach (string variable in FileNameFormatHelper.GetAllowedVariables(
                     nameof(Config.PaidPostFileNameFormat), FileNameFormatScope.CreatorConfig))
        {
            PaidPostVariables.Add(variable);
        }

        foreach (string variable in FileNameFormatHelper.GetAllowedVariables(
                     nameof(Config.PostFileNameFormat), FileNameFormatScope.CreatorConfig))
        {
            PostVariables.Add(variable);
        }

        foreach (string variable in FileNameFormatHelper.GetAllowedVariables(
                     nameof(Config.PaidMessageFileNameFormat), FileNameFormatScope.CreatorConfig))
        {
            PaidMessageVariables.Add(variable);
        }

        foreach (string variable in FileNameFormatHelper.GetAllowedVariables(
                     nameof(Config.MessageFileNameFormat), FileNameFormatScope.CreatorConfig))
        {
            MessageVariables.Add(variable);
        }

        SelectedPaidPostVariable = PaidPostVariables.FirstOrDefault() ?? string.Empty;
        SelectedPostVariable = PostVariables.FirstOrDefault() ?? string.Empty;
        SelectedPaidMessageVariable = PaidMessageVariables.FirstOrDefault() ?? string.Empty;
        SelectedMessageVariable = MessageVariables.FirstOrDefault() ?? string.Empty;
    }

    public void OpenForAdd()
    {
        Log.Information("=== OpenForAdd called ===");
        IsEditMode = false;
        OriginalUsername = string.Empty;
        Username = string.Empty;
        PaidPostFileNameFormat = string.Empty;
        PostFileNameFormat = string.Empty;
        PaidMessageFileNameFormat = string.Empty;
        MessageFileNameFormat = string.Empty;
        ClearValidationErrors();
        ClearAllPreviews();
        Log.Information("About to set IsOpen = true");
        IsOpen = true;
        Log.Information("=== OpenForAdd: IsOpen is now {IsOpen} ===", IsOpen);
    }

    public void OpenForEdit(string username, CreatorConfig config)
    {
        IsEditMode = true;
        OriginalUsername = username;
        Username = username;
        PaidPostFileNameFormat = config.PaidPostFileNameFormat ?? string.Empty;
        PostFileNameFormat = config.PostFileNameFormat ?? string.Empty;
        PaidMessageFileNameFormat = config.PaidMessageFileNameFormat ?? string.Empty;
        MessageFileNameFormat = config.MessageFileNameFormat ?? string.Empty;
        ClearValidationErrors();
        UpdateAllPreviews();
        IsOpen = true;
    }

    public (string Username, CreatorConfig Config)? GetResult()
    {
        if (!Validate())
        {
            return null;
        }

        CreatorConfig config = new()
        {
            PaidPostFileNameFormat =
                NormalizeOptionalFileNameFormat(PaidPostFileNameFormat),
            PostFileNameFormat = NormalizeOptionalFileNameFormat(PostFileNameFormat),
            PaidMessageFileNameFormat =
                NormalizeOptionalFileNameFormat(PaidMessageFileNameFormat),
            MessageFileNameFormat = NormalizeOptionalFileNameFormat(MessageFileNameFormat)
        };

        return (Username.Trim(), config);
    }

    [RelayCommand]
    private void InsertPaidPostVariable()
    {
        if (!string.IsNullOrWhiteSpace(SelectedPaidPostVariable))
        {
            PaidPostFileNameFormat += $"{{{SelectedPaidPostVariable}}}";
        }
    }

    [RelayCommand]
    private void InsertPostVariable()
    {
        if (!string.IsNullOrWhiteSpace(SelectedPostVariable))
        {
            PostFileNameFormat += $"{{{SelectedPostVariable}}}";
        }
    }

    [RelayCommand]
    private void InsertPaidMessageVariable()
    {
        if (!string.IsNullOrWhiteSpace(SelectedPaidMessageVariable))
        {
            PaidMessageFileNameFormat += $"{{{SelectedPaidMessageVariable}}}";
        }
    }

    [RelayCommand]
    private void InsertMessageVariable()
    {
        if (!string.IsNullOrWhiteSpace(SelectedMessageVariable))
        {
            MessageFileNameFormat += $"{{{SelectedMessageVariable}}}";
        }
    }

    [RelayCommand]
    private void Confirm()
    {
        if (Validate())
        {
            _onClose(true);
        }
    }

    [RelayCommand]
    private void Cancel() => _onClose(false);

    partial void OnIsOpenChanged(bool value) => Log.Information("*** IsOpen property changed to: {Value} ***", value);

    partial void OnUsernameChanged(string value)
    {
        if (_isNormalizingUsername)
        {
            return;
        }

        string trimmed = value.Trim();
        if (!string.Equals(value, trimmed, StringComparison.Ordinal))
        {
            _isNormalizingUsername = true;
            Username = trimmed;
            _isNormalizingUsername = false;
        }

        UsernameError = string.Empty;
    }

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnPaidPostFileNameFormatChanged(string value) =>
        HandleFileNameFormatChanged(
            () => PaidPostFileNameFormatError = string.Empty,
            UpdatePaidPostPreview);

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnPostFileNameFormatChanged(string value) =>
        HandleFileNameFormatChanged(
            () => PostFileNameFormatError = string.Empty,
            UpdatePostPreview);

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnPaidMessageFileNameFormatChanged(string value) =>
        HandleFileNameFormatChanged(
            () => PaidMessageFileNameFormatError = string.Empty,
            UpdatePaidMessagePreview);

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnMessageFileNameFormatChanged(string value) =>
        HandleFileNameFormatChanged(
            () => MessageFileNameFormatError = string.Empty,
            UpdateMessagePreview);

    private bool Validate()
    {
        ClearValidationErrors();
        TrimInputValues();

        bool isValid = true;

        if (string.IsNullOrWhiteSpace(Username))
        {
            UsernameError = "Username is required.";
            isValid = false;
        }

        string trimmedUsername = Username.Trim();
        if (isValid && (!IsEditMode || trimmedUsername != OriginalUsername))
        {
            if (_isUsernameDuplicate())
            {
                UsernameError = "A config for this username already exists.";
                isValid = false;
            }
        }

        ValidateFileNameFormatUniqueness(PaidPostFileNameFormat, message => PaidPostFileNameFormatError = message,
            ref isValid);
        ValidateFileNameFormatUniqueness(PostFileNameFormat, message => PostFileNameFormatError = message,
            ref isValid);
        ValidateFileNameFormatUniqueness(PaidMessageFileNameFormat, message => PaidMessageFileNameFormatError = message,
            ref isValid);
        ValidateFileNameFormatUniqueness(MessageFileNameFormat, message => MessageFileNameFormatError = message,
            ref isValid);

        return isValid;
    }

    private void ClearValidationErrors()
    {
        UsernameError = string.Empty;
        PaidPostFileNameFormatError = string.Empty;
        PostFileNameFormatError = string.Empty;
        PaidMessageFileNameFormatError = string.Empty;
        MessageFileNameFormatError = string.Empty;
    }

    private void TrimInputValues()
    {
        Username = Username.Trim();
        PaidPostFileNameFormat = PaidPostFileNameFormat.Trim();
        PostFileNameFormat = PostFileNameFormat.Trim();
        PaidMessageFileNameFormat = PaidMessageFileNameFormat.Trim();
        MessageFileNameFormat = MessageFileNameFormat.Trim();
    }

    private static string? NormalizeOptionalFileNameFormat(string format) =>
        string.IsNullOrWhiteSpace(format)
            ? null
            : ConfigStringInputHelper.NormalizeEscapedBackslashes(format);

    private static void ValidateFileNameFormatUniqueness(
        string format,
        Action<string> setError,
        ref bool isValid)
    {
        if (string.IsNullOrWhiteSpace(format) || FileNameFormatHelper.HasRequiredUniqueToken(format))
        {
            setError(string.Empty);
            return;
        }

        setError(FileNameFormatHelper.UniqueTokenValidationMessage);
        isValid = false;
    }

    private static void HandleFileNameFormatChanged(
        Action clearError,
        Action updatePreview)
    {
        clearError();
        updatePreview();
    }

    private void ClearAllPreviews()
    {
        PaidPostSegments.Clear();
        PostSegments.Clear();
        PaidMessageSegments.Clear();
        MessageSegments.Clear();
        UnknownPaidPostVariablesMessage = string.Empty;
        UnknownPostVariablesMessage = string.Empty;
        UnknownPaidMessageVariablesMessage = string.Empty;
        UnknownMessageVariablesMessage = string.Empty;
    }

    private void UpdateAllPreviews()
    {
        UpdatePaidPostPreview();
        UpdatePostPreview();
        UpdatePaidMessagePreview();
        UpdateMessagePreview();
    }

    private void UpdatePaidPostPreview() =>
        UpdateFileNamePreview(
            PaidPostFileNameFormat,
            PaidPostSegments,
            FileNameFormatHelper.GetAllowedVariables(
                nameof(Config.PaidPostFileNameFormat), FileNameFormatScope.CreatorConfig),
            msg => UnknownPaidPostVariablesMessage = msg);

    private void UpdatePostPreview() =>
        UpdateFileNamePreview(
            PostFileNameFormat,
            PostSegments,
            FileNameFormatHelper.GetAllowedVariables(
                nameof(Config.PostFileNameFormat), FileNameFormatScope.CreatorConfig),
            msg => UnknownPostVariablesMessage = msg);

    private void UpdatePaidMessagePreview() =>
        UpdateFileNamePreview(
            PaidMessageFileNameFormat,
            PaidMessageSegments,
            FileNameFormatHelper.GetAllowedVariables(
                nameof(Config.PaidMessageFileNameFormat), FileNameFormatScope.CreatorConfig),
            msg => UnknownPaidMessageVariablesMessage = msg);

    private void UpdateMessagePreview() =>
        UpdateFileNamePreview(
            MessageFileNameFormat,
            MessageSegments,
            FileNameFormatHelper.GetAllowedVariables(
                nameof(Config.MessageFileNameFormat), FileNameFormatScope.CreatorConfig),
            msg => UnknownMessageVariablesMessage = msg);

    private static void UpdateFileNamePreview(string format,
        ObservableCollection<FileNameFormatSegmentViewModel> segments,
        IReadOnlyList<string> allowedVariables, Action<string> setUnknownMessage)
    {
        FileNameFormatPreviewResult preview = FileNameFormatHelper.BuildPreview(format, allowedVariables);
        segments.Clear();
        foreach (FileNameFormatSegment segment in preview.Segments)
        {
            segments.Add(new FileNameFormatSegmentViewModel(segment.Text, segment.Foreground));
        }

        setUnknownMessage(preview.UnknownVariablesMessage);
    }
}
