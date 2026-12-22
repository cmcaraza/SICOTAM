using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SICOTAM.Models;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public sealed partial class OfflineMapItemViewModel : ObservableObject
{
    private static readonly Brush ActiveBorderBrush = new SolidColorBrush(Color.FromArgb("#22C55E"));
    private static readonly Brush InactiveBorderBrush = new SolidColorBrush(Color.FromArgb("#334155"));

    private readonly Action<OfflineMapItemViewModel> _onActivate;
    private readonly Action<OfflineMapItemViewModel> _onCenter;
    private readonly Func<OfflineMapItemViewModel, Task> _onDelete;

    public OfflineMapInfo Info { get; }

    public string FileName => Info.FileName;
    public string DisplayName => Info.DisplayName;
    public string SummaryLine => Info.SummaryLine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotActive))]
    [NotifyPropertyChangedFor(nameof(BorderStroke))]
    private bool _isActive;

    public bool IsNotActive => !IsActive;
    public Brush BorderStroke => IsActive ? ActiveBorderBrush : InactiveBorderBrush;

    public OfflineMapItemViewModel(
        OfflineMapInfo info,
        bool isActive,
        Action<OfflineMapItemViewModel> onActivate,
        Action<OfflineMapItemViewModel> onCenter,
        Func<OfflineMapItemViewModel, Task> onDelete)
    {
        Info = info;
        _isActive = isActive;
        _onActivate = onActivate;
        _onCenter = onCenter;
        _onDelete = onDelete;
    }

    [RelayCommand]
    private void Activate() => _onActivate(this);

    [RelayCommand]
    private void Center() => _onCenter(this);

    [RelayCommand]
    private Task DeleteAsync() => _onDelete(this);
}

public sealed partial class OfflineMapsViewModel : ObservableObject
{
    private readonly IOfflineMapStorageService _storage;
    private readonly IAppNavigationService _navigationService;
    private readonly ITacticalLogService _logService;
    private bool _suppressOsmNotify;
    private bool _initialized;

    public event Action<OfflineMapInfo?, bool>? BaseMapChanged;
    public event Action<OfflineMapInfo>? CenterOnOfflineMapRequested;
    public event Action<bool, bool, bool, bool>? TacticalLayersVisibilityChanged;

    public ObservableCollection<OfflineMapItemViewModel> Maps { get; } = [];

    public OfflineMapInfo? ActiveMapInfo { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(ImportMbTilesCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMaps))]
    private bool _hasMaps;

    [ObservableProperty]
    private bool _hasActiveOfflineMap;

    [ObservableProperty]
    private string _activeMapStatusText = "Sin mapa offline activo (usando mapa base online).";

    [ObservableProperty]
    private string _statusMessage = "Importa un archivo .mbtiles para operar 100 % sin conexión.";

    [ObservableProperty]
    private bool _isOsmEnabled = true;

    [ObservableProperty]
    private bool _showTracksLayer = true;

    [ObservableProperty]
    private bool _showPoisLayer = true;

    [ObservableProperty]
    private bool _showAoisLayer = true;

    [ObservableProperty]
    private bool _showTrailsLayer = true;

    public bool IsNotBusy => !IsBusy;
    public bool HasNoMaps => !HasMaps;

    public OfflineMapsViewModel(
        IOfflineMapStorageService storage,
        IAppNavigationService navigationService,
        ITacticalLogService logService)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
    }

    public void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;
        RefreshMaps();
    }

    public void RefreshMaps()
    {
        IReadOnlyList<OfflineMapInfo> available = _storage.GetAvailableMaps();
        OfflineMapInfo? active = _storage.GetActiveMap();

        ActiveMapInfo = active;
        HasActiveOfflineMap = active is not null;

        _suppressOsmNotify = true;
        try
        {
            IsOsmEnabled = _storage.IsOsmFallbackEnabled;
        }
        finally
        {
            _suppressOsmNotify = false;
        }

        Maps.Clear();
        foreach (OfflineMapInfo map in available)
        {
            bool isActive = active is not null &&
                            string.Equals(map.FileName, active.FileName, StringComparison.OrdinalIgnoreCase);

            Maps.Add(new OfflineMapItemViewModel(
                map,
                isActive,
                ActivateMapItem,
                CenterOnMapItem,
                DeleteMapItemAsync));
        }

        HasMaps = Maps.Count > 0;
        UpdateActiveStatusLabel();
    }

    partial void OnIsOsmEnabledChanged(bool value)
    {
        if (_suppressOsmNotify)
            return;

        _storage.IsOsmFallbackEnabled = value;
        UpdateActiveStatusLabel();
        _logService.Log("MAP", $"OpenStreetMap online: {(value ? "ACTIVO" : "APAGADO (OPSEC)")}");
        BaseMapChanged?.Invoke(ActiveMapInfo, value);
    }

    partial void OnShowTracksLayerChanged(bool value) => NotifyLayerVisibility();
    partial void OnShowPoisLayerChanged(bool value) => NotifyLayerVisibility();
    partial void OnShowAoisLayerChanged(bool value) => NotifyLayerVisibility();
    partial void OnShowTrailsLayerChanged(bool value) => NotifyLayerVisibility();

    private void NotifyLayerVisibility()
    {
        TacticalLayersVisibilityChanged?.Invoke(
            ShowTracksLayer,
            ShowPoisLayer,
            ShowAoisLayer,
            ShowTrailsLayer);
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ImportMbTilesAsync()
    {
        IsBusy = true;
        StatusMessage = "Copiando y validando archivo .mbtiles (puede tardar unos segundos)...";

        try
        {
            OfflineMapImportResult result = await _storage.ImportMbTilesAsync();
            StatusMessage = result.Message;

            if (!result.Success || result.MapInfo is null)
                return;

            RefreshMaps();
            BaseMapChanged?.Invoke(ActiveMapInfo, IsOsmEnabled);

            if (ActiveMapInfo is not null)
            {
                CenterOnOfflineMapRequested?.Invoke(ActiveMapInfo);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CenterOnActiveMap()
    {
        if (ActiveMapInfo is not null)
        {
            CenterOnOfflineMapRequested?.Invoke(ActiveMapInfo);
        }
    }

    [RelayCommand]
    private void DeactivateOfflineMap()
    {
        if (ActiveMapInfo is null)
            return;

        _storage.SetActiveMap(null);
        ActiveMapInfo = null;
        HasActiveOfflineMap = false;

        foreach (OfflineMapItemViewModel item in Maps)
            item.IsActive = false;

        UpdateActiveStatusLabel();
        StatusMessage = "Mapa offline desactivado.";
        BaseMapChanged?.Invoke(null, IsOsmEnabled);
    }

    private void ActivateMapItem(OfflineMapItemViewModel item)
    {
        _storage.SetActiveMap(item.FileName);
        _storage.IsOsmFallbackEnabled = false;

        ActiveMapInfo = item.Info;
        HasActiveOfflineMap = true;

        _suppressOsmNotify = true;
        try
        {
            IsOsmEnabled = false;
        }
        finally
        {
            _suppressOsmNotify = false;
        }

        foreach (OfflineMapItemViewModel entry in Maps)
        {
            entry.IsActive = string.Equals(entry.FileName, item.FileName, StringComparison.OrdinalIgnoreCase);
        }

        UpdateActiveStatusLabel();
        StatusMessage = $"Mapa '{item.DisplayName}' activado (OSM apagado por OPSEC).";
        _logService.Log("MAP", $"Mapa offline activo: {item.DisplayName}");

        BaseMapChanged?.Invoke(ActiveMapInfo, IsOsmEnabled);
        CenterOnOfflineMapRequested?.Invoke(item.Info);
    }

    private void CenterOnMapItem(OfflineMapItemViewModel item)
    {
        CenterOnOfflineMapRequested?.Invoke(item.Info);
    }

    private async Task DeleteMapItemAsync(OfflineMapItemViewModel item)
    {
        bool confirmed = await _navigationService.ShowConfirmationAsync(
            "Eliminar mapa offline",
            $"¿Eliminar '{item.DisplayName}' ({item.Info.SizeLabel}) del dispositivo?",
            "Eliminar",
            "Cancelar");

        if (!confirmed)
            return;

        bool wasActive = item.IsActive;
        if (wasActive)
        {
            // Libera el archivo SQLite en Mapsui antes de borrarlo del disco
            ActiveMapInfo = null;
            HasActiveOfflineMap = false;
            BaseMapChanged?.Invoke(null, IsOsmEnabled);
        }

        bool deleted = _storage.DeleteMap(item.FileName);
        RefreshMaps();

        StatusMessage = deleted
            ? $"Mapa '{item.DisplayName}' eliminado."
            : $"No se pudo eliminar '{item.DisplayName}'.";
    }

    private void UpdateActiveStatusLabel()
    {
        if (ActiveMapInfo is not null)
        {
            string osmSuffix = IsOsmEnabled ? " + OSM respaldo" : " · 100 % OFFLINE";
            ActiveMapStatusText = $"ACTIVO: {ActiveMapInfo.DisplayName} ({ActiveMapInfo.SummaryLine}){osmSuffix}";
        }
        else if (IsOsmEnabled)
        {
            ActiveMapStatusText = "Modo online: OpenStreetMap activo (sin .mbtiles seleccionado).";
        }
        else
        {
            ActiveMapStatusText = "Sin mapa base activo (solo capas tácticas sobre fondo oscuro).";
        }
    }
}