using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SICOTAM.Models;
using SICOTAM.Persistence;
using SICOTAM.Persistence.Catalogs;
using SICOTAM.Protocol;
using SICOTAM.Protocol.Nmea;
using SICOTAM.Services;
using System.Security.Cryptography;
using System.Text;

namespace SICOTAM.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly IPlanComnsPickerService _pickerService;
    private readonly IPlanComnsLoader _planLoader;
    private readonly IItdlController _itdlController;
    private readonly IAppNavigationService _navigationService;
    private readonly ITacticalLogService _logService;
    private readonly IMissionDatabaseService _missionDb;
    private readonly ITacticalCatalogService _catalogService;
    private readonly IHarrisNmeaListener _harrisNmeaListener;
    private readonly IOwnPositionBftService _bftService;
    private int _itdlInitialized;

    public MapViewModel MapVm { get; }
    public ChatViewModel ChatVm { get; }
    public LogViewModel LogVm { get; }
    public CopViewModel CopVm { get; }
    public DrawingViewModel DrawingVm { get; }
    public OfflineMapsViewModel OfflineMapsVm { get; }

    [ObservableProperty]
    private string _missionSummaryText = "FOLIO: -- | ID: Detectando... | NODOS: 0";

    [ObservableProperty]
    private string _hudFolio = "--";

    [ObservableProperty]
    private string _hudIdentity = "Detectando...";

    [ObservableProperty]
    private string _hudLinkStatus = "ENLACE: INICIANDO";

    [ObservableProperty]
    private string _hudModeBadge = "RF";

    [ObservableProperty]
    private string _activePlanFileName = "--";

    [ObservableProperty]
    private int _registeredNodesCount;

    [ObservableProperty]
    private bool _isMenuExpanded = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsChatPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsDrawingPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsMapsPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsLinkPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsGpsPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsPlanComnsPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsImagesPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsLogPanelOpen))]
    [NotifyPropertyChangedFor(nameof(IsFinishPanelOpen))]
    [NotifyPropertyChangedFor(nameof(ActivePanelTitle))]
    private TacticalPanel _activePanel = TacticalPanel.None;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRfOnlySelected))]
    [NotifyPropertyChangedFor(nameof(IsWanOnlySelected))]
    [NotifyPropertyChangedFor(nameof(IsHybridLinkSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedLinkModeDescription))]
    private string _selectedLinkMode = "RF";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInternalGpsSelected))]
    [NotifyPropertyChangedFor(nameof(IsExternalGpsSelected))]
    [NotifyPropertyChangedFor(nameof(SelectedGpsSourceDescription))]
    private string _selectedGpsSource = "Internal";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(RotatePlanComnsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExitSessionCommand))]
    [NotifyCanExecuteChangedFor(nameof(PurgeMissionCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _planRotationStatus = "Plan vigente operando en RAM.";

    [ObservableProperty]
    private bool _isBftEnabled;

    [ObservableProperty]
    private bool _canUseBft = true;

    [ObservableProperty]
    private string _bftStatusText = "BFT en silencio (solo posición local).";

    [ObservableProperty]
    private string _bftButtonText = "ACTIVAR BFT (TX POSICIÓN)";

    public bool IsNotBusy => !IsBusy;
    public bool IsAnyPanelOpen => ActivePanel != TacticalPanel.None;
    public bool IsChatPanelOpen => ActivePanel == TacticalPanel.Chat;
    public bool IsDrawingPanelOpen => ActivePanel == TacticalPanel.Drawing;
    public bool IsMapsPanelOpen => ActivePanel == TacticalPanel.Maps;
    public bool IsLinkPanelOpen => ActivePanel == TacticalPanel.Link;
    public bool IsGpsPanelOpen => ActivePanel == TacticalPanel.Gps;
    public bool IsPlanComnsPanelOpen => ActivePanel == TacticalPanel.PlanComns;
    public bool IsImagesPanelOpen => ActivePanel == TacticalPanel.Images;
    public bool IsLogPanelOpen => ActivePanel == TacticalPanel.Log;
    public bool IsFinishPanelOpen => ActivePanel == TacticalPanel.Finish;

    public bool IsRfOnlySelected => SelectedLinkMode == "RF";
    public bool IsWanOnlySelected => SelectedLinkMode == "WAN";
    public bool IsHybridLinkSelected => SelectedLinkMode == "RF+WAN";

    public string SelectedLinkModeDescription => SelectedLinkMode switch
    {
        "RF" => "Solo RF: Multicast UDP sobre Wi-Fi táctico (Harris ANW2C).",
        "WAN" => "Solo WAN: Unicast cifrado por Tailscale / 4G (próxima fase).",
        "RF+WAN" => "Híbrido RF + WAN: Doble socket simultáneo (próxima fase).",
        _ => string.Empty
    };

    public bool IsInternalGpsSelected => SelectedGpsSource == "Internal";
    public bool IsExternalGpsSelected => SelectedGpsSource == "External";

    public string SelectedGpsSourceDescription => SelectedGpsSource switch
    {
        "Internal" => "Fuente seleccionada: GPS interno GNSS del dispositivo móvil.",
        "External" => "Fuente seleccionada: GPS externo (Radio Harris NMEA UDP).",
        _ => string.Empty
    };

    public string ActivePanelTitle => ActivePanel switch
    {
        TacticalPanel.Chat => "CHAT TÁCTICO",
        TacticalPanel.Drawing => "HERRAMIENTAS DE DIBUJO",
        TacticalPanel.Maps => "CARTOGRAFÍA OFFLINE",
        TacticalPanel.Link => "ENLACE (RF / WAN)",
        TacticalPanel.Gps => "GPS Y POSICIÓN",
        TacticalPanel.PlanComns => "PLAN DE COMUNICACIONES",
        TacticalPanel.Images => "IMÁGENES TÁCTICAS",
        TacticalPanel.Log => "LOG DE OPERACIONES",
        TacticalPanel.Finish => "FINALIZAR / PURGAR",
        _ => string.Empty
    };

    public MainViewModel(
        MapViewModel mapVm,
        ChatViewModel chatVm,
        LogViewModel logVm,
        CopViewModel copVm,
        DrawingViewModel drawingVm,
        OfflineMapsViewModel offlineMapsVm,
        IPlanComnsRegistry planRegistry,
        IPlanComnsPickerService pickerService,
        IPlanComnsLoader planLoader,
        IItdlController itdlController,
        IAppNavigationService navigationService,
        ITacticalLogService logService,
        IMissionDatabaseService missionDb,
        ITacticalCatalogService catalogService,
        IItdlBackgroundService backgroundService,
        IHarrisNmeaListener harrisNmeaListener,
        IOwnPositionBftService bftService)
    {
        MapVm = mapVm ?? throw new ArgumentNullException(nameof(mapVm));
        ChatVm = chatVm ?? throw new ArgumentNullException(nameof(chatVm));
        LogVm = logVm ?? throw new ArgumentNullException(nameof(logVm));
        CopVm = copVm ?? throw new ArgumentNullException(nameof(copVm));
        DrawingVm = drawingVm ?? throw new ArgumentNullException(nameof(drawingVm));
        OfflineMapsVm = offlineMapsVm ?? throw new ArgumentNullException(nameof(offlineMapsVm));
        _planRegistry = planRegistry ?? throw new ArgumentNullException(nameof(planRegistry));
        _pickerService = pickerService ?? throw new ArgumentNullException(nameof(pickerService));
        _planLoader = planLoader ?? throw new ArgumentNullException(nameof(planLoader));
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        _missionDb = missionDb ?? throw new ArgumentNullException(nameof(missionDb));
        _catalogService = catalogService ?? throw new ArgumentNullException(nameof(catalogService));
        _harrisNmeaListener = harrisNmeaListener ?? throw new ArgumentNullException(nameof(harrisNmeaListener));
        _bftService = bftService ?? throw new ArgumentNullException(nameof(bftService));

        ArgumentNullException.ThrowIfNull(backgroundService);
        backgroundService.TaskRemoved += OnAndroidTaskRemoved;
        _itdlController.StatusChanged += OnItdlStatusChanged;
        DrawingVm.MapPickModeChanged += OnDrawingMapPickModeChanged;
        _harrisNmeaListener.PositionDecoded += OnHarrisNmeaPositionDecoded;
        MapVm.PositionReceived += OnLocalPositionReceived;
        _bftService.StateChanged += SyncBftUiState;
    }

    partial void OnActivePanelChanged(TacticalPanel value)
    {
        ChatVm.SetPanelOpen(value == TacticalPanel.Chat);
        if (value == TacticalPanel.Drawing)
        {
            DrawingVm.EnsureCatalogsLoaded();
        }
        if (value == TacticalPanel.Maps)
        {
            OfflineMapsVm.RefreshMaps();
        }
        if (value != TacticalPanel.None)
        {
            CopVm.IsSummaryPanelOpen = false;
            CopVm.IsRadialMenuOpen = false;
        }
    }

    public async Task InitializeItdlAsync()
    {
        if (Interlocked.Exchange(ref _itdlInitialized, 1) == 1)
            return;

        try
        {
            if (!_planRegistry.IsPlanLoaded)
            {
                _logService.Log("ERROR", "No hay un Plan de Comunicaciones cargado en memoria.");
                RefreshMissionSummary();
                return;
            }

            RefreshMissionSummary();

            _logService.Log(
                "PLAN",
                $"Plan activo | Folio: {_planRegistry.ActiveFolio} | Nodos: {_planRegistry.NodeCount} | KDF: {_planRegistry.ActiveAlgorithm}");

            await _catalogService.InitializeAsync();
            DrawingVm.EnsureCatalogsLoaded();

            byte[]? missionKey = _planRegistry.GetActiveMissionKey();
            if (missionKey is not null)
            {
                bool dbReady = await _missionDb.OpenMissionAsync(_planRegistry.ActiveFolio, missionKey);
                if (dbReady)
                {
                    await ChatVm.LoadHistoryAsync();
                    await CopVm.LoadFromMissionDbAsync();
                }
            }

            _bftService.SetGpsSource(SelectedGpsSource == "External");
            _bftService.StartSession();
            await MapVm.StartTrackingAsync();

            await _itdlController.StartAsync();
            await _harrisNmeaListener.StartAsync();

            RefreshMissionSummary();
            SyncBftUiState();
        }
        catch (Exception ex)
        {
            _logService.Log("ERROR", $"Error iniciando sesión táctica: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ToggleMenu() => IsMenuExpanded = !IsMenuExpanded;

    [RelayCommand]
    private void TogglePanel(string? panelName)
    {
        if (!Enum.TryParse<TacticalPanel>(panelName, ignoreCase: true, out var target))
            return;

        if (ActivePanel == target)
        {
            ActivePanel = TacticalPanel.None;
        }
        else
        {
            ActivePanel = target;
            IsMenuExpanded = false;
        }
    }

    [RelayCommand]
    private void ClosePanel() => ActivePanel = TacticalPanel.None;

    [RelayCommand]
    private void SelectLinkMode(string? mode)
    {
        if (mode is "RF" or "WAN" or "RF+WAN")
        {
            SelectedLinkMode = mode;
            HudModeBadge = mode;
            _logService.Log("ENLACE", $"Modo seleccionado: {mode}");
        }
    }

    [RelayCommand]
    private Task OpenSettingsAsync() => _navigationService.NavigateToSettingsPageAsync();

    [RelayCommand]
    private async Task SelectGpsSourceAsync(string? source)
    {
        if (source is "Internal" or "External")
        {
            SelectedGpsSource = source;
            bool isExternal = source == "External";
            _bftService.SetGpsSource(isExternal);
            await MapVm.SetGpsSourceAsync(useExternalHarris: isExternal);
            _logService.Log("GPS", $"Fuente seleccionada: {source}");
            SyncBftUiState();
        }
    }

    [RelayCommand]
    private void ToggleBft()
    {
        BftToggleResult result = _bftService.ToggleBft();
        SyncBftUiState();
        if (!result.Success)
        {
            _ = _navigationService.ShowMessageAsync("BFT — Posición Propia", result.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task RotatePlanComnsAsync()
    {
        IsBusy = true;
        PlanRotationStatus = "Esperando selección de nuevo Plan CSV...";
        byte[]? pickedBytes = null;

        try
        {
            PickedPlanFile picked = await _pickerService.PickCsvInMemoryAsync();
            pickedBytes = picked.ContentBytes;

            if (!picked.Success)
            {
                PlanRotationStatus = picked.Cancelled
                    ? "Rotación cancelada. Se mantiene el plan vigente."
                    : (picked.ErrorMessage ?? "No se pudo leer el archivo seleccionado.");
                return;
            }

            PlanRotationStatus = $"Derivando llaves de '{picked.FileName}' (PBKDF2-HMAC-SHA256)...";

            await using var memoryStream = new MemoryStream(picked.ContentBytes, writable: false);
            PlanComnsLoadResult loadResult = await _planLoader.LoadFromCsvAsync(memoryStream);

            if (!loadResult.Success)
            {
                string errorDetail = loadResult.ErrorMessage ?? "Plan de comunicaciones inválido.";
                PlanRotationStatus = $"Plan rechazado: {errorDetail}";
                _logService.Log("PLAN", $"Rotación rechazada: {errorDetail}");
                await _navigationService.ShowMessageAsync("Plan rechazado", errorDetail);
                return;
            }

            string localIp = _itdlController.LocalIpHost ?? string.Empty;
            var localMatch = string.IsNullOrWhiteSpace(localIp)
                ? null
                : loadResult.Nodes.FirstOrDefault(n =>
                    string.Equals(n.IpHost, localIp, StringComparison.OrdinalIgnoreCase));

            string identityLine = localMatch is not null
                ? $"Identidad local: {localMatch.NameCpa} ({localMatch.IpHost})"
                : "Aviso: la IP actual no aparece en este plan (el enlace quedará en espera).";

            bool confirmed = await _navigationService.ShowConfirmationAsync(
                "Aplicar nuevo Plan de Comunicaciones",
                $"Archivo: {picked.FileName}\n" +
                $"Nuevo Folio: {loadResult.FolioSanitizado}\n" +
                $"Nodos: {loadResult.Nodes.Count}\n" +
                $"{identityLine}\n\n" +
                "¿Reemplazar las llaves activas en caliente?",
                "Aplicar Plan",
                "Cancelar");

            if (!confirmed)
            {
                PlanRotationStatus = "Rotación cancelada por el operador.";
                return;
            }

            string previousFolio = _planRegistry.ActiveFolio;

            bool committed = _planRegistry.LoadPlan(loadResult, picked.FileName);
            if (!committed)
            {
                PlanRotationStatus = "Error al aplicar el nuevo plan en memoria.";
                return;
            }

            byte[]? newMissionKey = _planRegistry.GetActiveMissionKey();
            if (newMissionKey is not null)
            {
                bool rotatedDb = await _missionDb.RotateMissionKeyAsync(loadResult.FolioSanitizado, newMissionKey);
                if (rotatedDb && !string.Equals(previousFolio, loadResult.FolioSanitizado, StringComparison.OrdinalIgnoreCase))
                {
                    await ChatVm.LoadHistoryAsync();
                    await CopVm.LoadFromMissionDbAsync();
                }
            }

            await _itdlController.StartAsync();
            _bftService.ResetForPlanRotation();

            PlanRotationStatus = $"Rotación exitosa | Folio: {loadResult.FolioSanitizado} ({loadResult.Nodes.Count} nodos)";
            _logService.Log(
                "PLAN",
                $"ROTACIÓN EN CALIENTE | Folio: {loadResult.FolioSanitizado} | Nodos: {loadResult.Nodes.Count}");
            RefreshMissionSummary();
            SyncBftUiState();
        }
        catch (Exception ex)
        {
            PlanRotationStatus = $"Error en rotación: {ex.Message}";
            _logService.Log("ERROR", $"Error en rotación de plan: {ex.Message}");
        }
        finally
        {
            if (pickedBytes is not null && pickedBytes.Length > 0)
            {
                CryptographicOperations.ZeroMemory(pickedBytes);
            }

            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ExitSessionAsync()
    {
        bool confirmed = await _navigationService.ShowConfirmationAsync(
            "Finalizar sesión",
            "Se detendrá el enlace ITDL y volverás a la pantalla de inicio. La BD cifrada de la misión se conservará para reanudar tras cambio de batería.",
            "Salir",
            "Cancelar");

        if (!confirmed)
            return;

        IsBusy = true;
        try
        {
            _bftService.StopSession();
            _harrisNmeaListener.Stop();
            MapVm.StopTracking();
            _itdlController.Stop();
            CopVm.ClearSessionState();
            DrawingVm.ResetSessionState();
            await _missionDb.CloseAsync();
            LogVm.ClearSessionState();
            Interlocked.Exchange(ref _itdlInitialized, 0);
            ActivePanel = TacticalPanel.None;
            _navigationService.NavigateToStartPage();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task PurgeMissionAsync()
    {
        bool confirmed = await _navigationService.ShowConfirmationAsync(
            "PURGA TÁCTICA DE MISIÓN",
            "Esta acción detendrá el enlace ITDL, eliminará la BD cifrada de este Folio y limpiará las llaves de memoria RAM.\n\n¿Confirmas purgar todo?",
            "SÍ, PURGAR",
            "Cancelar");

        if (!confirmed)
            return;

        IsBusy = true;
        try
        {
            _bftService.StopSession();
            _harrisNmeaListener.Stop();
            MapVm.StopTracking();
            _itdlController.Stop();
            ChatVm.ClearSessionState();
            CopVm.ClearSessionState();
            DrawingVm.ResetSessionState();
            await _missionDb.PurgeActiveMissionAsync();
            _planRegistry.ClearPlan();
            LogVm.ClearSessionState();
            Interlocked.Exchange(ref _itdlInitialized, 0);
            ActivePanel = TacticalPanel.None;
            _navigationService.NavigateToStartPage();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnHarrisNmeaPositionDecoded(TacticalNode node, HarrisNmeaFix fix)
    {
        bool isMyNode =
            (!string.IsNullOrWhiteSpace(_itdlController.LocalIpHost) &&
             string.Equals(node.IpHost, _itdlController.LocalIpHost, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(_itdlController.LocalNameCpa) &&
             string.Equals(node.NameCpa, _itdlController.LocalNameCpa, StringComparison.OrdinalIgnoreCase));

        if (isMyNode)
        {
            double? speedMps = fix.SpeedKnots.HasValue ? fix.SpeedKnots.Value * 0.514444 : null;
            var gpsPos = new GpsPosition(
                fix.Latitude,
                fix.Longitude,
                fix.AltitudeMeters,
                speedMps,
                fix.CourseDegrees,
                fix.UtcTimestamp)
            {
                Provider = "HARRIS"
            };

            MapVm.ApplyExternalHarrisPosition(gpsPos, node.NameCpa);
            return;
        }

        CopVm.RegisterHarrisTrack(node, fix);
    }

    private void OnLocalPositionReceived(object? sender, GpsPosition position)
    {
        _bftService.OnPositionFixReceived(position, MapVm.IsUsingExternalGps);

        var (lat, lon, altMeters, speedMps, courseDeg, _) = position;
        var (ownId, callSign, role) = ResolveOwnTacticalIdentity();

        CopVm.UpdateOwnPosition(
            ownId,
            callSign,
            role,
            lat,
            lon,
            altMeters,
            speedMps,
            courseDeg,
            MapVm.IsUsingExternalGps,
            position.AccuracyMeters);

        _ = PersistOwnPointAndRefreshTrailAsync(
            ownId,
            callSign,
            lat,
            lon,
            altMeters ?? 0.0,
            position.AccuracyMeters,
            speedMps);
    }

    private async Task PersistOwnPointAndRefreshTrailAsync(
        byte[] ownId,
        string callSign,
        double latitude,
        double longitude,
        double altitudeMeters,
        double? accuracyMeters,
        double? speedMps)
    {
        bool saved = await _missionDb.SaveLocalPositionIfMovedAsync(
            ownId,
            callSign,
            latitude,
            longitude,
            altitudeMeters,
            accuracyMeters,
            speedMps).ConfigureAwait(false);

        if (saved)
        {
            CopVm.AppendOwnTrailPoint(latitude, longitude);
        }
    }

    private (byte[] IdTactico, string CallSign, string Role) ResolveOwnTacticalIdentity()
    {
        if (!string.IsNullOrWhiteSpace(_itdlController.LocalIpHost))
        {
            byte[]? csvId = _planRegistry.GetIdTacticoForIp(_itdlController.LocalIpHost);
            if (csvId is { Length: > 0 })
            {
                string name = _itdlController.LocalNameCpa ?? "LOCAL";
                string role = _planRegistry.GetNodeByNameCpa(name)?.Role ?? "TIERRA";
                return (csvId, name, role);
            }
        }

        string folio = string.IsNullOrWhiteSpace(_planRegistry.ActiveFolio) ? "SIN_FOLIO" : _planRegistry.ActiveFolio;
        byte[] fallbackId = SHA256.HashData(Encoding.UTF8.GetBytes($"OWN|{folio}"));
        return (fallbackId, "MI POSICIÓN", "TIERRA");
    }

    private void OnDrawingMapPickModeChanged(bool isPicking)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            ActivePanel = isPicking ? TacticalPanel.None : TacticalPanel.Drawing;
        });
    }

    private void OnAndroidTaskRemoved()
    {
        Interlocked.Exchange(ref _itdlInitialized, 0);

        _ = Task.Run(async () =>
        {
            try
            {
                _bftService.StopSession();
                _harrisNmeaListener.Stop();
                MapVm.StopTracking();
                _itdlController.Stop();
                await _missionDb.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MainViewModel] Error en cierre por TaskRemoved: {ex.Message}");
            }
        });
    }

    private void OnItdlStatusChanged(string _) => RefreshMissionSummary();

    private void SyncBftUiState()
    {
        bool enabled = _bftService.IsBftEnabled;
        bool canUse = _bftService.CanUseBft;
        string summary = _bftService.StatusSummary;
        string btnText = !canUse
            ? "BFT BLOQUEADO (GPS EXTERNO HARRIS)"
            : (enabled ? "DETENER BFT (SILENCIO TX)" : "ACTIVAR BFT (TX POSICIÓN)");

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsBftEnabled = enabled;
            CanUseBft = canUse;
            BftStatusText = summary;
            BftButtonText = btnText;
        });
    }

    private void RefreshMissionSummary()
    {
        string folio = string.IsNullOrWhiteSpace(_planRegistry.ActiveFolio)
            ? "--"
            : _planRegistry.ActiveFolio;

        string identity = !string.IsNullOrWhiteSpace(_itdlController.LocalNameCpa) &&
                          !string.IsNullOrWhiteSpace(_itdlController.LocalIpHost)
            ? $"{_itdlController.LocalNameCpa} ({_itdlController.LocalIpHost})"
            : "Detectando...";

        string linkStatus = _itdlController.IsRunning ? "ITDL ACTIVO" : "EN ESPERA";
        string planFile = string.IsNullOrWhiteSpace(_planRegistry.ActivePlanFileName)
            ? "--"
            : _planRegistry.ActivePlanFileName;
        int nodeCount = _planRegistry.NodeCount;
        string summary = $"FOLIO: {folio}  |  ID: {identity}  |  NODOS: {nodeCount}";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            HudFolio = folio;
            HudIdentity = identity;
            HudLinkStatus = linkStatus;
            ActivePlanFileName = planFile;
            RegisteredNodesCount = nodeCount;
            MissionSummaryText = summary;
        });
    }
}