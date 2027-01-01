//using Android.Telephony;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SICOTAM.Persistence.Catalogs;
using SICOTAM.Protocol;
using SICOTAM.Services;
using System.Collections.ObjectModel;
using System.Xml;

namespace SICOTAM.ViewModels;

public enum SettingsTab
{
    Network,
    Catalogs
}

public sealed record CatalogOption(
    TacticalCatalogType Type,
    string DisplayName,
    string CharsetLabel);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly INetworkSettingsService _networkSettings;
    private readonly ITacticalCatalogService _catalogService;
    private readonly IAppNavigationService _navigationService;

    // --- Navegación por pestañas inferiores ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetworkTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsCatalogsTabSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveTabSubtitle))]
    private SettingsTab _activeTab = SettingsTab.Network;

    public bool IsNetworkTabSelected => ActiveTab == SettingsTab.Network;
    public bool IsCatalogsTabSelected => ActiveTab == SettingsTab.Catalogs;

    public string ActiveTabSubtitle => ActiveTab switch
    {
        SettingsTab.Network => "Parámetros de Red ITDL y Harris NMEA",
        SettingsTab.Catalogs => "Catálogos Tácticos Doctrinales (catalogs.db)",
        _ => "Configuración General"
    };

    // --- Parámetros de red ITDL y Harris NMEA ---
    [ObservableProperty]
    private string _multicastAddress = string.Empty;

    [ObservableProperty]
    private string _portText = string.Empty;

    [ObservableProperty]
    private string _wanPortText = string.Empty;

    [ObservableProperty]
    private string _ttlText = string.Empty;

    [ObservableProperty]
    private string _heartbeatIntervalText = string.Empty;

    [ObservableProperty]
    private string _presenceTimeoutText = string.Empty;

    [ObservableProperty]
    private string _harrisNmeaPortText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetDefaultsCommand))]
    private bool _isNetworkEditingEnabled;

    [ObservableProperty]
    private string _statusMessage = "Parámetros de red bloqueados. Marca la casilla para editar.";

    [ObservableProperty]
    private bool _hasError;

    // --- Catálogos tácticos (catalogs.db) ---
    public IReadOnlyList<CatalogOption> CatalogOptions { get; }

    public ObservableCollection<string> SelectedCatalogItems { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCatalogItemCommand))]
    private bool _isCatalogEditingEnabled;

    [ObservableProperty]
    private CatalogOption? _selectedCatalogOption;

    [ObservableProperty]
    private string _selectedCatalogSummary = "Cargando catálogos...";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCatalogItemCommand))]
    private string _newCatalogDescription = string.Empty;

    [ObservableProperty]
    private string _normalizedPreview = "--";

    [ObservableProperty]
    private string _hashHexPreview = "--";

    [ObservableProperty]
    private string _catalogStatusMessage = "Catálogos precargados desde doctrina ITZAMNÁ.";

    [ObservableProperty]
    private bool _catalogHasError;

    public SettingsViewModel(
        INetworkSettingsService networkSettings,
        ITacticalCatalogService catalogService,
        IAppNavigationService navigationService)
    {
        _networkSettings = networkSettings ?? throw new ArgumentNullException(nameof(networkSettings));
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));

        CatalogOptions =
        [
            CreateOption(TacticalCatalogType.ClassPoi),
            CreateOption(TacticalCatalogType.ClassAoi),
            CreateOption(TacticalCatalogType.TypeAoi),
            CreateOption(TacticalCatalogType.ClassTrack),
            CreateOption(TacticalCatalogType.TrackIdentity),
            CreateOption(TacticalCatalogType.DimencionBatalla),
            CreateOption(TacticalCatalogType.FuenteTrack),
            CreateOption(TacticalCatalogType.FuentePoiAoi),
            CreateOption(TacticalCatalogType.NameRolEdt),
            CreateOption(TacticalCatalogType.FuentePvlo),
            CreateOption(TacticalCatalogType.RolSistema)
        ];

        _selectedCatalogOption = CatalogOptions[0];
        LoadFieldsFromSettings();
    }

    public async Task EnsureCatalogsLoadedAsync()
    {
        await _catalogService.InitializeAsync();
        RefreshSelectedCatalogList();
        UpdateHashPreview();
    }

    [RelayCommand]
    private void SelectTab(string? tabName)
    {
        if (Enum.TryParse<SettingsTab>(tabName, ignoreCase: true, out var target))
        {
            ActiveTab = target;
        }
    }

    partial void OnIsNetworkEditingEnabledChanged(bool value)
    {
        HasError = false;

        if (value)
        {
            StatusMessage = "Edición de red habilitada. Modifica los valores y pulsa GUARDAR RED.";
        }
        else
        {
            LoadFieldsFromSettings();
            StatusMessage = "Parámetros de red bloqueados. Marca la casilla para editar.";
        }
    }

    partial void OnIsCatalogEditingEnabledChanged(bool value)
    {
        CatalogHasError = false;

        if (!value)
        {
            NewCatalogDescription = string.Empty;
            CatalogStatusMessage = "Alta en catálogos bloqueada. Marca la casilla para agregar registros.";
        }
        else
        {
            CatalogStatusMessage = "Alta habilitada. Escribe la descripción y verifica el hash SHA-256.";
        }
    }

    partial void OnSelectedCatalogOptionChanged(CatalogOption? value)
    {
        CatalogHasError = false;
        RefreshSelectedCatalogList();
        UpdateHashPreview();
    }

    partial void OnNewCatalogDescriptionChanged(string value)
    {
        UpdateHashPreview();
    }

    [RelayCommand]
    private void ToggleNetworkEditing()
    {
        IsNetworkEditingEnabled = !IsNetworkEditingEnabled;
    }

    [RelayCommand]
    private void ToggleCatalogEditing()
    {
        IsCatalogEditingEnabled = !IsCatalogEditingEnabled;
    }

    [RelayCommand(CanExecute = nameof(IsNetworkEditingEnabled))]
    private void Save()
    {
        HasError = false;

        if (!int.TryParse(PortText?.Trim(), out int port))
        {
            HasError = true;
            StatusMessage = "El puerto UDP ITDL RF debe ser un número entero válido.";
            return;
        }

        if (!int.TryParse(WanPortText?.Trim(), out int wanPort))
        {
            HasError = true;
            StatusMessage = "El puerto UDP ITDL WAN debe ser un número entero válido.";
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

        if (!int.TryParse(PresenceTimeoutText?.Trim(), out int presenceTimeoutSec))
        {
            HasError = true;
            StatusMessage = "El timeout de presencia debe ser un número entero válido en segundos.";
            return;
        }

        if (!int.TryParse(HarrisNmeaPortText?.Trim(), out int harrisNmeaPort))
        {
            HasError = true;
            StatusMessage = "El puerto UDP Harris NMEA debe ser un número entero válido.";
            return;
        }

        if (!_networkSettings.TryValidateAndSave(
                MulticastAddress,
                port,
                wanPort,
                ttl,
                heartbeatMs,
                presenceTimeoutSec,
                harrisNmeaPort,
                out string errorMessage))
        {
            HasError = true;
            StatusMessage = errorMessage;
            return;
        }

        IsNetworkEditingEnabled = false;
        HasError = false;
        StatusMessage = $"Configuración guardada (RF :{port} | WAN :{wanPort} | Timeout {presenceTimeoutSec} s | NMEA :{harrisNmeaPort}).";
    }

    [RelayCommand(CanExecute = nameof(IsNetworkEditingEnabled))]
    private void ResetDefaults()
    {
        _networkSettings.ResetToDefaults();
        IsNetworkEditingEnabled = false;
        HasError = false;
        StatusMessage =
            $"Valores restaurados a fábrica ({ItdlConstants.DefaultMulticastAddress}:{ItdlConstants.DefaultRfPort} | WAN :{ItdlConstants.DefaultWanPort} | TTL {ItdlConstants.DefaultMulticastTtl} | HB {ItdlConstants.DefaultHeartbeatIntervalMs} ms | Timeout {ItdlConstants.DefaultPresenceTimeoutSeconds} s | NMEA :{ItdlConstants.DefaultHarrisNmeaPort}).";
    }

    private bool CanAddCatalogItem() =>
        IsCatalogEditingEnabled &&
        SelectedCatalogOption is not null &&
        !string.IsNullOrWhiteSpace(NewCatalogDescription);

    [RelayCommand(CanExecute = nameof(CanAddCatalogItem))]
    private async Task AddCatalogItemAsync()
    {
        if (SelectedCatalogOption is null)
            return;

        var result = await _catalogService.AddCustomItemAsync(
            SelectedCatalogOption.Type,
            NewCatalogDescription);

        CatalogHasError = !result.Success;
        CatalogStatusMessage = result.Message;

        if (result.Success)
        {
            NewCatalogDescription = string.Empty;
            RefreshSelectedCatalogList();
            UpdateHashPreview();
        }
    }

    [RelayCommand]
    private Task GoBackAsync() => _navigationService.GoBackAsync();

    private void LoadFieldsFromSettings()
    {
        _networkSettings.LoadIntoOptions();
        var opt = _networkSettings.CurrentOptions;

        MulticastAddress = opt.MulticastAddress;
        PortText = opt.Port.ToString();
        WanPortText = opt.WanPort.ToString();
        TtlText = opt.MulticastTtl.ToString();
        HeartbeatIntervalText = opt.HeartbeatIntervalMs.ToString();
        PresenceTimeoutText = opt.PresenceTimeoutSeconds.ToString();
        HarrisNmeaPortText = opt.HarrisNmeaPort.ToString();
    }

    private void RefreshSelectedCatalogList()
    {
        if (SelectedCatalogOption is null || !_catalogService.IsInitialized)
            return;

        IReadOnlyList<TacticalCatalogItem> items = _catalogService.GetItems(SelectedCatalogOption.Type);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            SelectedCatalogItems.Clear();
            foreach (var item in items)
            {
                string originTag = item.IsCustom ? "[LOCAL]" : "[BASE]";
                SelectedCatalogItems.Add($"• {item.Descripcion} {originTag}");
            }

            string parityLabel = _catalogService.ParityVerified ? "PARIDAD OK" : "REVISAR PARIDAD";
            SelectedCatalogSummary =
                $"{items.Count} registros | {SelectedCatalogOption.CharsetLabel} | {parityLabel}";
        });
    }

    private void UpdateHashPreview()
    {
        if (SelectedCatalogOption is null || string.IsNullOrWhiteSpace(NewCatalogDescription))
        {
            NormalizedPreview = "--";
            HashHexPreview = "--";
            return;
        }

        if (_catalogService.TryComputeHash(
                SelectedCatalogOption.Type,
                NewCatalogDescription,
                out string normalized,
                out _,
                out string hashHex,
                out string errorMessage))
        {
            NormalizedPreview = $"{normalized} ({SelectedCatalogOption.CharsetLabel})";
            HashHexPreview = hashHex;
            CatalogHasError = false;
        }
        else
        {
            NormalizedPreview = errorMessage;
            HashHexPreview = "--";
            CatalogHasError = true;
        }
    }

    private static CatalogOption CreateOption(TacticalCatalogType type) =>
        new(type, type.GetDisplayName(), type.GetCharsetLabel());
}