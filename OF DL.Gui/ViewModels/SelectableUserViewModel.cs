using CommunityToolkit.Mvvm.ComponentModel;

namespace OF_DL.Gui.ViewModels;

public partial class SelectableUserViewModel(string username, long userId, DateTime? expirationDate) : ViewModelBase
{
    public string Username { get; } = username;

    public long UserId { get; } = userId;

    public DateTime? ExpirationDate { get; } = expirationDate;

    public string ExpirationDateDisplay => ExpirationDate?.ToString("yyyy-MM-dd") ?? "—";

    public event EventHandler? SelectionChanged;

    [ObservableProperty] private bool _isSelected;

    // ReSharper disable once UnusedParameterInPartialMethod
    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke(this, EventArgs.Empty);
}
