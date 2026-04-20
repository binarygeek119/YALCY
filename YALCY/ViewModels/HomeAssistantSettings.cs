using System.Windows.Input;
using ReactiveUI;

namespace YALCY.ViewModels;

public partial class MainWindowViewModel
{
    private string? _homeAssistantUrl;
    private string? _homeAssistantToken;
    private string? _homeAssistantLightEntityIds;
    private string _homeAssistantStatus = string.Empty;
    private string _homeAssistantMessage = string.Empty;
    public ICommand ValidateHomeAssistantCommand { get; set; } = null!;
    public ICommand SaveHomeAssistantSettingsCommand { get; set; } = null!;

    public string? HomeAssistantUrl
    {
        get => _homeAssistantUrl;
        set
        {
            if (_homeAssistantUrl == value) return;
            _homeAssistantUrl = value;
            OnPropertyChanged();
        }
    }

    public string? HomeAssistantToken
    {
        get => _homeAssistantToken;
        set
        {
            if (_homeAssistantToken == value) return;
            _homeAssistantToken = value;
            OnPropertyChanged();
        }
    }

    public string? HomeAssistantLightEntityIds
    {
        get => _homeAssistantLightEntityIds;
        set
        {
            if (_homeAssistantLightEntityIds == value) return;
            _homeAssistantLightEntityIds = value;
            OnPropertyChanged();
        }
    }

    public string HomeAssistantStatus
    {
        get => _homeAssistantStatus;
        set
        {
            if (_homeAssistantStatus == value) return;
            _homeAssistantStatus = value;
            OnPropertyChanged();
        }
    }

    public string HomeAssistantMessage
    {
        get => _homeAssistantMessage;
        set
        {
            if (_homeAssistantMessage == value) return;
            _homeAssistantMessage = value;
            OnPropertyChanged();
        }
    }

    private void FeedInHomeAssistantSettings()
    {
        HomeAssistantUrl = SettingsManager.HomeAssistantUrl;
        HomeAssistantToken = SettingsManager.HomeAssistantToken;
        HomeAssistantLightEntityIds = SettingsManager.HomeAssistantLightEntityIds;
        HomeAssistantStatus = "Home Assistant status: Currently doing nothing.";
        HomeAssistantMessage = string.Empty;
    }
}
