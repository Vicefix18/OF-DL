using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OF_DL.Models.Config;

namespace OF_DL.Gui.ViewModels;

public partial class CreatorConfigRowViewModel(
    string username,
    CreatorConfig config,
    Action<CreatorConfigRowViewModel> onDelete,
    Action<CreatorConfigRowViewModel> onEdit)
    : ViewModelBase
{
    [ObservableProperty] private string _username = username;
    [ObservableProperty] private CreatorConfig _config = config;

    [RelayCommand]
    private void Delete() => onDelete(this);

    [RelayCommand]
    private void Edit() => onEdit(this);
}
