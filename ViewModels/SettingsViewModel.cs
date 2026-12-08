using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly INetworkSettingsService _networkSettings;
    private readonly IAppNavigationService _navigationService;

    [ObservableProperty]
    private string _multicastAddress = string.Empty;

    [ObservableProperty]
    private string _portText = string.Empty;

    [ObservableProperty]
    private string _ttlText = string.Empty;

    [ObservableProperty]
    private string _heartbeatIntervalText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetDefaultsCommand))]
    private bool _isEditingEnabled;

    [ObservableProperty]
    private string _statusMessage = "Parámetros bloqueados (solo lectura). Marca la casilla para editar.";

    [ObservableProperty]
    private bool _hasError;

    public SettingsViewModel(
        INetworkSettingsService networkSettings,
        IAppNavigationService navigationService)
    {
        _networkSettings = networkSettings ?? throw new ArgumentNullException(nameof(networkSettings));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));

        LoadFieldsFromSettings();
    }

    partial void OnIsEditingEnabledChanged(bool value)
    {
        HasError = false;

        if (value)
        {
            StatusMessage = "Edición habilitada. Modifica los valores y pulsa GUARDAR.";
        }
        else
        {
            LoadFieldsFromSettings();
            StatusMessage = "Parámetros bloqueados (solo lectura). Marca la casilla para editar.";
        }
    }

    [RelayCommand]
    private void ToggleEditing()
    {
        IsEditingEnabled = !IsEditingEnabled;
    }

    [RelayCommand(CanExecute = nameof(IsEditingEnabled))]
    private void Save()
    {
        HasError = false;

        if (!int.TryParse(PortText?.Trim(), out int port))
        {
            HasError = true;
            StatusMessage = "El puerto UDP debe ser un número entero válido.";
            return;
        }

        if (!int.TryParse(TtlText?.Trim(), out int ttl))
        {
            HasError = true;
            StatusMessage = "El TTL debe ser un número entero válido.";
            return;
        }

        if (!int.TryParse(HeartbeatIntervalText?.Trim(), out int heartbeatMs))
        {
            HasError = true;
            StatusMessage = "El intervalo de Heartbeat debe ser un número entero válido en milisegundos.";
            return;
        }

        if (!_networkSettings.TryValidateAndSave(
                MulticastAddress,
                port,
                ttl,
                heartbeatMs,
                out string errorMessage))
        {
            HasError = true;
            StatusMessage = errorMessage;
            return;
        }

        IsEditingEnabled = false;
        HasError = false;
        StatusMessage = "Configuración ITDL guardada correctamente.";
    }

    [RelayCommand(CanExecute = nameof(IsEditingEnabled))]
    private void ResetDefaults()
    {
        _networkSettings.ResetToDefaults();
        IsEditingEnabled = false;
        HasError = false;
        StatusMessage = "Valores ITDL restaurados a fábrica (239.168.20.2:5005 | TTL 32 | HB 1000 ms).";
    }

    [RelayCommand]
    private Task GoBackAsync() => _navigationService.GoBackAsync();

    private void LoadFieldsFromSettings()
    {
        _networkSettings.LoadIntoOptions();
        var opt = _networkSettings.CurrentOptions;

        MulticastAddress = opt.MulticastAddress;
        PortText = opt.Port.ToString();
        TtlText = opt.MulticastTtl.ToString();
        HeartbeatIntervalText = opt.HeartbeatIntervalMs.ToString();
    }
}