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

public sealed partial class OfflineVectorLayerItemViewModel : ObservableObject
{
    private static readonly Brush InactiveBorderBrush = new SolidColorBrush(Color.FromArgb("#334155"));

    private readonly Action<OfflineVectorLayerItemViewModel, bool> _onToggleEnabled;
    private readonly Action<OfflineVectorLayerItemViewModel> _onCenter;
    private readonly Func<OfflineVectorLayerItemViewModel, Task> _onDelete;

    public OfflineVectorLayerInfo Info { get; }

    public string LayerKey => Info.LayerKey;
    public string FileName => Info.FileName;
    public string DisplayName => Info.DisplayName;
    public string SummaryLine => Info.SummaryLine;
    public Brush AccentBrush { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BorderStroke))]
    private bool _isEnabled;

    public Brush BorderStroke => IsEnabled ? AccentBrush : InactiveBorderBrush;

    public OfflineVectorLayerItemViewModel(
        OfflineVectorLayerInfo info,
        bool isEnabled,
        Action<OfflineVectorLayerItemViewModel, bool> onToggleEnabled,
        Action<OfflineVectorLayerItemViewModel> onCenter,
        Func<OfflineVectorLayerItemViewModel, Task> onDelete)
    {
        Info = info;
        _isEnabled = isEnabled;
        _onToggleEnabled = onToggleEnabled;
        _onCenter = onCenter;
        _onDelete = onDelete;
        AccentBrush = new SolidColorBrush(Color.FromArgb(info.AccentHex));
    }

    partial void OnIsEnabledChanged(bool value) => _onToggleEnabled(this, value);

    [RelayCommand]
    private void Center() => _onCenter(this);

    [RelayCommand]
    private Task DeleteAsync() => _onDelete(this);
}

public sealed partial class OfflineMapsViewModel : ObservableObject
{
    private readonly IOfflineMapStorageService _storage;
    private readonly IOfflineVectorStorageService _vectorStorage;
    private readonly IAppNavigationService _navigationService;
    private readonly ITacticalLogService _logService;
    private bool _suppressOsmNotify;
    private bool _initialized;

    public event Action<OfflineMapInfo?, bool>? BaseMapChanged;
    public event Action<OfflineMapInfo>? CenterOnOfflineMapRequested;
    public event Action<IReadOnlyList<OfflineVectorLayerInfo>>? VectorLayersChanged;
    public event Action<OfflineVectorLayerInfo>? CenterOnVectorLayerRequested;
    public event Action<bool, bool, bool, bool>? TacticalLayersVisibilityChanged;

    public ObservableCollection<OfflineMapItemViewModel> Maps { get; } = [];
    public ObservableCollection<OfflineVectorLayerItemViewModel> VectorLayers { get; } = [];

    public OfflineMapInfo? ActiveMapInfo { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(ImportMbTilesCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportVectorCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMaps))]
    private bool _hasMaps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoVectorLayers))]
    private bool _hasVectorLayers;

    [ObservableProperty]
    private bool _hasActiveOfflineMap;

    [ObservableProperty]
    private string _activeMapStatusText = "Sin mapa offline activo (usando mapa base online).";

    [ObservableProperty]
    private string _statusMessage = "Importa un archivo .mbtiles para operar 100 % sin conexión.";

    [ObservableProperty]
    private string _vectorStatusMessage = "Importa capas .gpkg o .geojson para encenderlas sobre el mapa base.";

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
    public bool HasNoVectorLayers => !HasVectorLayers;

    public OfflineMapsViewModel(
        IOfflineMapStorageService storage,
        IOfflineVectorStorageService vectorStorage,
        IAppNavigationService navigationService,
        ITacticalLogService logService)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _vectorStorage = vectorStorage ?? throw new ArgumentNullException(nameof(vectorStorage));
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

    public IReadOnlyList<OfflineVectorLayerInfo> GetEnabledVectorLayers()
    {
        return VectorLayers
            .Where(v => v.IsEnabled)
            .Select(v => v.Info)
            .ToArray();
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

        RefreshVectorLayersList();
    }

    private void RefreshVectorLayersList()
    {
        IReadOnlyList<OfflineVectorLayerInfo> availableVectors = _vectorStorage.GetAvailableLayers();
        IReadOnlySet<string> enabledKeys = _vectorStorage.GetEnabledLayerKeys();

        VectorLayers.Clear();
        foreach (OfflineVectorLayerInfo layer in availableVectors)
        {
            bool enabled = enabledKeys.Contains(layer.LayerKey);
            VectorLayers.Add(new OfflineVectorLayerItemViewModel(
                layer,
                enabled,
                ToggleVectorLayerEnabled,
                CenterOnVectorItem,
                DeleteVectorItemAsync));
        }

        HasVectorLayers = VectorLayers.Count > 0;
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

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ImportVectorAsync()
    {
        IsBusy = true;
        VectorStatusMessage = "Leyendo y validando capas (.gpkg / .geojson)...";

        try
        {
            OfflineVectorImportResult result = await _vectorStorage.ImportVectorFileAsync();
            VectorStatusMessage = result.Message;

            if (!result.Success || result.ImportedLayers.Count == 0)
                return;

            RefreshVectorLayersList();
            VectorLayersChanged?.Invoke(GetEnabledVectorLayers());

            OfflineVectorLayerInfo? target = result.ImportedLayers.FirstOrDefault(l => l.HasBounds)
                ?? result.ImportedLayers[0];

            CenterOnVectorLayerRequested?.Invoke(target);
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

    private void ToggleVectorLayerEnabled(OfflineVectorLayerItemViewModel item, bool enabled)
    {
        _vectorStorage.SetLayerEnabled(item.LayerKey, enabled);
        VectorStatusMessage = $"Capa '{item.DisplayName}' {(enabled ? "activada" : "ocultada")}.";
        VectorLayersChanged?.Invoke(GetEnabledVectorLayers());
    }

    private void CenterOnVectorItem(OfflineVectorLayerItemViewModel item)
    {
        CenterOnVectorLayerRequested?.Invoke(item.Info);
    }

    private async Task DeleteVectorItemAsync(OfflineVectorLayerItemViewModel item)
    {
        int layersInFile = VectorLayers.Count(v =>
            string.Equals(v.FileName, item.FileName, StringComparison.OrdinalIgnoreCase));

        string extraWarning = layersInFile > 1
            ? $"\n\nNota: este archivo contiene {layersInFile} capas y se eliminarán todas."
            : string.Empty;

        bool confirmed = await _navigationService.ShowConfirmationAsync(
            "Eliminar capa vectorial",
            $"¿Eliminar el archivo '{item.FileName}' ({item.Info.SizeLabel}) del dispositivo?{extraWarning}",
            "Eliminar",
            "Cancelar");

        if (!confirmed)
            return;

        bool deleted = _vectorStorage.DeleteVectorFile(item.FileName);
        RefreshVectorLayersList();
        VectorLayersChanged?.Invoke(GetEnabledVectorLayers());

        VectorStatusMessage = deleted
            ? $"Archivo '{item.FileName}' eliminado."
            : $"No se pudo eliminar '{item.FileName}'.";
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