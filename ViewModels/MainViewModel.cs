using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SICOTAM.Models;
using SICOTAM.Protocol;
using SICOTAM.Services;
using SICOTAM.Persistence.Catalogs;

namespace SICOTAM.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly IPlanComnsPickerService _pickerService;
    private readonly IPlanComnsLoader _planLoader;
    private readonly IItdlController _itdlController;
    private readonly IAppNavigationService _navigationService;
    private readonly ITacticalLogService _logService;
    private int _itdlInitialized;
    private readonly ITacticalCatalogService _catalogService;

    public MapViewModel MapVm { get; }
    public ChatViewModel ChatVm { get; }
    public LogViewModel LogVm { get; }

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
        "WAN" => "Solo WAN: Unicast cifrado por Tailscale / 4G (se conectará en Bloque 4).",
        "RF+WAN" => "Híbrido RF + WAN: Doble socket simultáneo (se conectará en Bloque 4).",
        _ => string.Empty
    };

    public bool IsInternalGpsSelected => SelectedGpsSource == "Internal";
    public bool IsExternalGpsSelected => SelectedGpsSource == "External";

    public string SelectedGpsSourceDescription => SelectedGpsSource switch
    {
        "Internal" => "Fuente seleccionada: GPS interno del dispositivo móvil.",
        "External" => "Fuente seleccionada: GPS externo (Radio Harris / receptor NMEA — Bloque 3).",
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
        IPlanComnsRegistry planRegistry,
        IPlanComnsPickerService pickerService,
        IPlanComnsLoader planLoader,
        IItdlController itdlController,
        IAppNavigationService navigationService,
        ITacticalLogService logService)
    {
        MapVm = mapVm ?? throw new ArgumentNullException(nameof(mapVm));
        ChatVm = chatVm ?? throw new ArgumentNullException(nameof(chatVm));
        LogVm = logVm ?? throw new ArgumentNullException(nameof(logVm));
        _planRegistry = planRegistry ?? throw new ArgumentNullException(nameof(planRegistry));
        _pickerService = pickerService ?? throw new ArgumentNullException(nameof(pickerService));
        _planLoader = planLoader ?? throw new ArgumentNullException(nameof(planLoader));
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));

        _itdlController.StatusChanged += OnItdlStatusChanged;
    }

    partial void OnActivePanelChanged(TacticalPanel value)
    {
        ChatVm.SetPanelOpen(value == TacticalPanel.Chat);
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
                $"Activo en RAM ({_planRegistry.ActivePlanFileName}) | " +
                $"Folio: {_planRegistry.ActiveFolio} | " +
                $"Nodos: {_planRegistry.NodeCount} | " +
                $"KDF: {_planRegistry.ActiveAlgorithm}");

            await _catalogService.InitializeAsync();
            await _itdlController.StartAsync();
            RefreshMissionSummary();
        }
        catch (Exception ex)
        {
            _logService.Log("ERROR", $"Error iniciando ITDL: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ToggleMenu()
    {
        IsMenuExpanded = !IsMenuExpanded;
    }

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
    private void ClosePanel()
    {
        ActivePanel = TacticalPanel.None;
    }

    [RelayCommand]
    private void SelectLinkMode(string? mode)
    {
        if (mode is "RF" or "WAN" or "RF+WAN")
        {
            SelectedLinkMode = mode;
            HudModeBadge = mode;
            _logService.Log("ENLACE", $"Modo seleccionado en UI: {mode}");
        }
    }

    [RelayCommand]
    private void SelectGpsSource(string? source)
    {
        if (source is "Internal" or "External")
        {
            SelectedGpsSource = source;
            _logService.Log("GPS", $"Fuente seleccionada en UI: {source}");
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
                    : picked.ErrorMessage;
                return;
            }

            PlanRotationStatus = $"Derivando llaves de '{picked.FileName}' (PBKDF2-HMAC-SHA256)...";

            await using var memoryStream = new MemoryStream(picked.ContentBytes, writable: false);
            PlanComnsLoadResult loadResult = await _planLoader.LoadFromCsvAsync(memoryStream);

            if (!loadResult.Success)
            {
                PlanRotationStatus = $"Plan rechazado: {loadResult.ErrorMessage}";
                _logService.Log("PLAN", $"Rotación rechazada: {loadResult.ErrorMessage}");
                await _navigationService.ShowMessageAsync("Plan rechazado", loadResult.ErrorMessage);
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

            bool committed = _planRegistry.LoadPlan(loadResult, picked.FileName);
            if (!committed)
            {
                PlanRotationStatus = "Error al aplicar el nuevo plan en memoria.";
                return;
            }

            // Paso 2B: re-cifrar aquí la base SQLCipher activa con la nueva MissionKey
            await _itdlController.StartAsync();

            PlanRotationStatus = $"Rotación exitosa | Folio: {loadResult.FolioSanitizado} ({loadResult.Nodes.Count} nodos)";
            _logService.Log(
                "PLAN",
                $"ROTACIÓN EN CALIENTE | Archivo: {picked.FileName} | Folio: {loadResult.FolioSanitizado} | Nodos: {loadResult.Nodes.Count}");
            RefreshMissionSummary();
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
            "Se detendrá el enlace ITDL y volverás a la pantalla de inicio. Los datos de misión se conservarán para reanudar tras cambio de batería.",
            "Salir",
            "Cancelar");

        if (!confirmed)
            return;

        IsBusy = true;
        try
        {
            _itdlController.Stop();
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
            "Esta acción detendrá el enlace ITDL, borrará el historial en memoria y eliminará los datos locales de la misión.\n\n¿Confirmas purgar todo?",
            "SÍ, PURGAR",
            "Cancelar");

        if (!confirmed)
            return;

        IsBusy = true;
        try
        {
            _itdlController.Stop();
            ChatVm.ClearSessionState();
            LogVm.ClearSessionState();
            // Paso 2B: eliminar aquí la base SQLCipher del Folio activo
            Interlocked.Exchange(ref _itdlInitialized, 0);
            ActivePanel = TacticalPanel.None;
            _navigationService.NavigateToStartPage();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OnItdlStatusChanged(string _) => RefreshMissionSummary();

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