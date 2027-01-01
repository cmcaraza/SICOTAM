using System.Net;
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
    private readonly IWanNetworkMonitorService _wanMonitor;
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
    [NotifyPropertyChangedFor(nameof(IsExternalGpsAllowed))]
    [NotifyPropertyChangedFor(nameof(ExternalGpsLockHint))]
    [NotifyPropertyChangedFor(nameof(SelectedLinkModeDescription))]
    private string _selectedLinkMode = "RF";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCotPrimarySelected))]
    [NotifyPropertyChangedFor(nameof(IsCotSecondarySelected))]
    private int _activeWanHubIndex = 1;

    [ObservableProperty]
    private bool _hasCotPrimary;

    [ObservableProperty]
    private bool _hasCotSecondary;

    [ObservableProperty]
    private string _cotPrimaryButtonText = "COT PRINCIPAL\n(Sin definir en CSV)";

    [ObservableProperty]
    private string _cotSecondaryButtonText = "COT SECUNDARIO\n(Sin definir en CSV)";

    [ObservableProperty]
    private bool _isTailscaleActive;

    [ObservableProperty]
    private string _tailscaleStatusText = "INACTIVO · Sin túnel VPN (100.x.y.z)";

    [ObservableProperty]
    private string _tailscaleActionMessage = "Usa Conectar VPN o abre Tailscale si Android restringe el intent.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyLinkAlert))]
    private bool _hasCotHeartbeatAlert;

    [ObservableProperty]
    private string _cotHeartbeatAlertText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyLinkAlert))]
    private bool _hasDualGatewayAlert;

    [ObservableProperty]
    private string _dualGatewayAlertText = string.Empty;

    [ObservableProperty]
    private string _gatewayLinkDetailText = string.Empty;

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
    public bool HasAnyLinkAlert => HasCotHeartbeatAlert || HasDualGatewayAlert;
    public bool IsCotPrimarySelected => ActiveWanHubIndex == 1;
    public bool IsCotSecondarySelected => ActiveWanHubIndex == 2;
    public bool IsExternalGpsAllowed => !IsWanOnlySelected;

    public string ExternalGpsLockHint => IsWanOnlySelected
        ? "GPS Externo (Harris :10011) desactivado automáticamente en modo Solo WAN."
        : string.Empty;

    public string SelectedLinkModeDescription => SelectedLinkMode switch
    {
        "RF" => "Solo RF: Multicast UDP (:5005) sobre Wi-Fi táctico (Harris ANW2C).",
        "WAN" => "Solo WAN: Unicast cifrado (:5006) por Tailscale hacia el COT seleccionado (Harris :10011 detenido).",
        "RF+WAN" => "Pasarela RF + WAN: Doble socket simultáneo (:5005 RF + :5006 Tailscale) con Split Horizon, caché IV (12 B / 10 s) y Harris NMEA (:10011) disponible.",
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
        IOwnPositionBftService bftService,
        IWanNetworkMonitorService wanMonitor)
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
        _wanMonitor = wanMonitor ?? throw new ArgumentNullException(nameof(wanMonitor));

        ArgumentNullException.ThrowIfNull(backgroundService);
        backgroundService.TaskRemoved += OnAndroidTaskRemoved;
        _itdlController.StatusChanged += OnItdlStatusChanged;
        _itdlController.CotHeartbeatAlertChanged += OnCotHeartbeatAlertChanged;
        _itdlController.DualGatewayAlertChanged += OnDualGatewayAlertChanged;
        _wanMonitor.WanStateChanged += OnWanStateChanged;
        _planRegistry.PlanUpdated += _ => RefreshWanHubButtons();
        DrawingVm.MapPickModeChanged += OnDrawingMapPickModeChanged;
        DrawingVm.EditCompleted += OnDrawingEditClosed;
        DrawingVm.EditCancelled += OnDrawingEditClosed;
        CopVm.EditTrackRequested += OnEditTrackRequested;
        CopVm.EditPoiRequested += OnEditPoiRequested;
        CopVm.EditAoiRequested += OnEditAoiRequested;
        _harrisNmeaListener.PositionDecoded += OnHarrisNmeaPositionDecoded;
        MapVm.PositionReceived += OnLocalPositionReceived;
        _bftService.StateChanged += SyncBftUiState;
    }

    partial void OnActivePanelChanged(TacticalPanel value)
    {
        ChatVm.SetPanelOpen(value == TacticalPanel.Chat);
        bool isTemporaryHideForMapPick = value == TacticalPanel.None && DrawingVm.IsPickingMapPoint;
        if (value != TacticalPanel.Drawing && DrawingVm.IsEditing && !isTemporaryHideForMapPick)
        {
            DrawingVm.CancelEditingSilently();
        }
        if (value == TacticalPanel.Drawing)
        {
            DrawingVm.EnsureCatalogsLoaded();
        }
        if (value == TacticalPanel.Maps)
        {
            OfflineMapsVm.RefreshMaps();
        }
        if (value == TacticalPanel.Link)
        {
            _wanMonitor.RefreshNow();
            RefreshWanUiState();
            RefreshWanHubButtons();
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
            if (_itdlController.ActiveLinkMode != ItdlLinkMode.Wan)
            {
                await _harrisNmeaListener.StartAsync();
            }

            _wanMonitor.RefreshNow();
            RefreshWanHubButtons();
            RefreshWanUiState();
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
    private async Task SelectLinkModeAsync(string? mode)
    {
        if (mode == "RF+WAN")
        {
            SelectedLinkMode = "RF+WAN";
            HudModeBadge = "RF+WAN";
            HasCotHeartbeatAlert = false;
            CotHeartbeatAlertText = string.Empty;

            // En RF + WAN el radio Harris permanece conectado: mantener :10011 y GPS Externo disponibles
            RefreshWanHubButtons();
            await _itdlController.SetLinkModeAsync(ItdlLinkMode.RfWan);
            await _harrisNmeaListener.StartAsync();
            _wanMonitor.RefreshNow();
            RefreshWanUiState();
            RefreshMissionSummary();
            SyncBftUiState();
            return;
        }

        if (mode == "WAN")
        {
            SelectedLinkMode = "WAN";
            HudModeBadge = "WAN";
            HasDualGatewayAlert = false;
            DualGatewayAlertText = string.Empty;

            // Doctrina v2.0.0: en Solo WAN detener Harris (:10011) y forzar GPS Interno
            _harrisNmeaListener.Stop();
            if (SelectedGpsSource != "Internal")
            {
                SelectedGpsSource = "Internal";
                _bftService.SetGpsSource(false);
                await MapVm.SetGpsSourceAsync(useExternalHarris: false);
                _logService.Log("GPS", "GPS Interno forzado automáticamente en modo Solo WAN (Harris :10011 detenido).");
            }
            else
            {
                _logService.Log("NMEA", "Listener Harris :10011 detenido automáticamente en modo Solo WAN.");
            }

            RefreshWanHubButtons();
            await _itdlController.SetLinkModeAsync(ItdlLinkMode.Wan);
            _wanMonitor.RefreshNow();
            RefreshWanUiState();
            RefreshMissionSummary();
            SyncBftUiState();
            return;
        }

        if (mode == "RF")
        {
            SelectedLinkMode = "RF";
            HudModeBadge = "RF";
            HasCotHeartbeatAlert = false;
            CotHeartbeatAlertText = string.Empty;

            await _itdlController.SetLinkModeAsync(ItdlLinkMode.Rf);
            await _harrisNmeaListener.StartAsync();
            RefreshMissionSummary();
            SyncBftUiState();
        }
    }

    [RelayCommand]
    private async Task SelectWanHubAsync(string? hubIndexText)
    {
        if (!int.TryParse(hubIndexText, out int hubIndex) || (hubIndex != 1 && hubIndex != 2))
            return;

        if (hubIndex == 1 && !HasCotPrimary)
            return;

        if (hubIndex == 2 && !HasCotSecondary)
            return;

        bool ok = await _itdlController.SetWanHubAsync(hubIndex);
        if (ok)
        {
            ActiveWanHubIndex = hubIndex;
            HasCotHeartbeatAlert = false;
            CotHeartbeatAlertText = string.Empty;
            RefreshMissionSummary();
        }
    }

    [RelayCommand]
    private void ConnectTailscale()
    {
        bool sent = _wanMonitor.TryRequestConnectVpn();
        TailscaleActionMessage = sent
            ? "Solicitud CONNECT_VPN enviada a Tailscale. Si Android la restringe, pulsa ABRIR TAILSCALE."
            : "No se pudo enviar CONNECT_VPN. Usa el botón respaldo ABRIR TAILSCALE.";
        _logService.Log("WAN", TailscaleActionMessage);

        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            _wanMonitor.RefreshNow();
            RefreshWanUiState();
        });
    }

    [RelayCommand]
    private void DisconnectTailscale()
    {
        bool sent = _wanMonitor.TryRequestDisconnectVpn();
        TailscaleActionMessage = sent
            ? "Solicitud DISCONNECT_VPN enviada a Tailscale."
            : "No se pudo enviar DISCONNECT_VPN. Usa ABRIR TAILSCALE para desconectar.";
        _logService.Log("WAN", TailscaleActionMessage);

        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            _wanMonitor.RefreshNow();
            RefreshWanUiState();
        });
    }

    [RelayCommand]
    private void OpenTailscaleApp()
    {
        bool opened = _wanMonitor.TryOpenTailscaleApp();
        TailscaleActionMessage = opened
            ? "Abriendo aplicación Tailscale..."
            : "Tailscale (com.tailscale.ipn) no está instalado o no accesible en este dispositivo.";
        _logService.Log("WAN", TailscaleActionMessage);
    }

    [RelayCommand]
    private void RefreshTailscaleState()
    {
        _wanMonitor.RefreshNow();
        RefreshWanUiState();
        RefreshWanHubButtons();
        RefreshMissionSummary();
    }

    [RelayCommand]
    private Task OpenSettingsAsync() => _navigationService.NavigateToSettingsPageAsync();

    [RelayCommand]
    private async Task SelectGpsSourceAsync(string? source)
    {
        if (source == "External" && IsWanOnlySelected)
        {
            _logService.Log("GPS", "GPS Externo (Harris) bloqueado en modo Solo WAN.");
            return;
        }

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

            ItdlLinkMode currentMode = _itdlController.ActiveLinkMode;
            TacticalNode? localMatch = currentMode switch
            {
                ItdlLinkMode.Wan => string.IsNullOrWhiteSpace(_itdlController.LocalIpWan)
                    ? null
                    : loadResult.Nodes.FirstOrDefault(n =>
                        string.Equals(n.IpWan, _itdlController.LocalIpWan, StringComparison.OrdinalIgnoreCase)),
                ItdlLinkMode.RfWan => loadResult.Nodes.FirstOrDefault(n =>
                    (!string.IsNullOrWhiteSpace(_itdlController.LocalIpHost) &&
                     string.Equals(n.IpHost, _itdlController.LocalIpHost, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(_itdlController.LocalIpWan) &&
                     string.Equals(n.IpWan, _itdlController.LocalIpWan, StringComparison.OrdinalIgnoreCase))),
                _ => string.IsNullOrWhiteSpace(_itdlController.LocalIpHost)
                    ? null
                    : loadResult.Nodes.FirstOrDefault(n =>
                        string.Equals(n.IpHost, _itdlController.LocalIpHost, StringComparison.OrdinalIgnoreCase))
            };

            string identityLine = localMatch is not null
                ? (currentMode == ItdlLinkMode.RfWan
                    ? $"Identidad local: {localMatch.NameCpa} (RF: {localMatch.IpHost} | WAN: {(string.IsNullOrWhiteSpace(localMatch.IpWan) ? "N/A" : localMatch.IpWan)})"
                    : $"Identidad local: {localMatch.NameCpa} ({(currentMode == ItdlLinkMode.Wan ? localMatch.IpWan : localMatch.IpHost)})")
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
            RefreshWanHubButtons();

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
            HasCotHeartbeatAlert = false;
            CotHeartbeatAlertText = string.Empty;
            HasDualGatewayAlert = false;
            DualGatewayAlertText = string.Empty;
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
            HasCotHeartbeatAlert = false;
            CotHeartbeatAlertText = string.Empty;
            HasDualGatewayAlert = false;
            DualGatewayAlertText = string.Empty;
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
        byte[]? activeId = _itdlController.LocalIdTactico;
        if (activeId is { Length: > 0 })
        {
            string name = _itdlController.LocalNameCpa ?? "LOCAL";
            string role = _planRegistry.GetNodeByIdTactico(activeId)?.Role
                ?? _planRegistry.GetNodeByNameCpa(name)?.Role
                ?? "TIERRA";
            return (activeId, name, role);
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

    private void OnEditTrackRequested(CopTrackItem track)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (DrawingVm.BeginEditTrack(track))
            {
                IsMenuExpanded = false;
                ActivePanel = TacticalPanel.Drawing;
            }
        });
    }

    private void OnEditPoiRequested(CopPoiItem poi)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (DrawingVm.BeginEditPoi(poi))
            {
                IsMenuExpanded = false;
                ActivePanel = TacticalPanel.Drawing;
            }
        });
    }

    private void OnEditAoiRequested(CopAoiItem aoi)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (DrawingVm.BeginEditAoi(aoi))
            {
                IsMenuExpanded = false;
                ActivePanel = TacticalPanel.Drawing;
            }
        });
    }

    private void OnDrawingEditClosed()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (ActivePanel == TacticalPanel.Drawing)
            {
                ActivePanel = TacticalPanel.None;
            }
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

    private void OnWanStateChanged(IPAddress? wanIp, string? interfaceName)
    {
        RefreshWanUiState();
        RefreshMissionSummary();
    }

    private void OnCotHeartbeatAlertChanged(bool isLost, string? alertMessage)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            HasCotHeartbeatAlert = isLost;
            CotHeartbeatAlertText = isLost ? (alertMessage ?? "⚠ SIN LATIDO DEL COT (>20 s)") : string.Empty;
        });
    }

    private void OnDualGatewayAlertChanged(bool isDetected, string? alertMessage)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            HasDualGatewayAlert = isDetected;
            DualGatewayAlertText = isDetected
                ? (alertMessage ?? "⚠ DOBLE PASARELA RF DETECTADA — Coordinar relevo manual.")
                : string.Empty;
        });
    }

    private void RefreshWanUiState()
    {
        bool active = _wanMonitor.IsVpnActive && _wanMonitor.LocalWanIp is not null;
        string status = active
            ? $"ACTIVO · {_wanMonitor.LocalWanIp} ({_wanMonitor.InterfaceName ?? "tun0"})"
            : "INACTIVO · Sin túnel Tailscale (100.x.y.z)";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsTailscaleActive = active;
            TailscaleStatusText = status;
        });
    }

    private void RefreshWanHubButtons()
    {
        TacticalNode? hub1 = _planRegistry.GetWanHubNode(1);
        TacticalNode? hub2 = _planRegistry.GetWanHubNode(2);

        bool has1 = hub1 is not null && !string.IsNullOrWhiteSpace(hub1.IpWan);
        bool has2 = hub2 is not null && !string.IsNullOrWhiteSpace(hub2.IpWan);

        string text1 = has1
            ? $"COT PRINCIPAL\n{hub1!.NameCpa} · {hub1.IpWan}"
            : "COT PRINCIPAL\n(No definido en CSV)";

        string text2 = has2
            ? $"COT SECUNDARIO\n{hub2!.NameCpa} · {hub2.IpWan}"
            : "COT SECUNDARIO\n(No definido en CSV)";

        int activeHub = _itdlController.ActiveWanHubIndex;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            HasCotPrimary = has1;
            HasCotSecondary = has2;
            CotPrimaryButtonText = text1;
            CotSecondaryButtonText = text2;
            ActiveWanHubIndex = activeHub;
        });
    }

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
                          !string.IsNullOrWhiteSpace(_itdlController.LocalActiveIp)
            ? $"{_itdlController.LocalNameCpa} ({_itdlController.LocalActiveIp})"
            : "Detectando...";

        string linkStatus = _itdlController.ActiveLinkMode switch
        {
            ItdlLinkMode.Wan => _itdlController.IsWanRunning
                ? $"WAN -> {_itdlController.ActiveCotName ?? "COT"}"
                : "WAN EN ESPERA",
            ItdlLinkMode.RfWan => _itdlController.IsGatewayActive
                ? $"GW ACTIVA <-> {_itdlController.ActiveCotName ?? "COT"}"
                : (_itdlController.IsRfRunning
                    ? "GW DEGRADADA (SOLO RF)"
                    : (_itdlController.IsWanRunning
                        ? $"GW DEGRADADA (SOLO WAN -> {_itdlController.ActiveCotName ?? "COT"})"
                        : "GW EN ESPERA (RF / WAN)")),
            _ => _itdlController.IsRfRunning ? "ITDL RF ACTIVO" : "EN ESPERA"
        };

        string gatewayDetail = string.Empty;
        if (_itdlController.ActiveLinkMode == ItdlLinkMode.RfWan)
        {
            string rfState = _itdlController.IsRfRunning
                ? $"RF :5005 ACTIVO ({_itdlController.LocalIpHost})"
                : "RF :5005 EN ESPERA";
            string wanState = _itdlController.IsWanRunning
                ? $"WAN :5006 ACTIVO ({_itdlController.LocalIpWan} -> {_itdlController.ActiveCotName ?? "COT"})"
                : "WAN :5006 EN ESPERA";
            string bridgeState = _itdlController.IsGatewayActive
                ? "PUENTEO RF ↔ WAN ACTIVO [GATEWAY ON]"
                : "PUENTEO EN PAUSA [GATEWAY OFF]";
            gatewayDetail = $"{rfState}\n{wanState}\n{bridgeState}";
        }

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
            GatewayLinkDetailText = gatewayDetail;
            ActivePlanFileName = planFile;
            RegisteredNodesCount = nodeCount;
            MissionSummaryText = summary;
        });
    }
}