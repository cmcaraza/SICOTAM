using CommunityToolkit.Mvvm.ComponentModel;
using SICOTAM.Protocol;

namespace SICOTAM.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly IItdlController _itdlController;
    private int _itdlInitialized;

    public MapViewModel MapVm { get; }
    public ChatViewModel ChatVm { get; }

    [ObservableProperty]
    private string _missionSummaryText = "FOLIO: -- | ID: Detectando... | NODOS: 0";

    public MainViewModel(
        MapViewModel mapVm,
        ChatViewModel chatVm,
        IPlanComnsRegistry planRegistry,
        IItdlController itdlController)
    {
        MapVm = mapVm;
        ChatVm = chatVm;
        _planRegistry = planRegistry;
        _itdlController = itdlController;

        _itdlController.StatusChanged += OnItdlStatusChanged;
    }

    public async Task InitializeItdlAsync()
    {
        if (Interlocked.Exchange(ref _itdlInitialized, 1) == 1)
            return;

        try
        {
            if (!_planRegistry.IsPlanLoaded)
            {
                ChatVm.AddSystemLog("ERROR: No hay un Plan de Comunicaciones cargado en memoria.");
                RefreshMissionSummary();
                return;
            }

            RefreshMissionSummary();

            ChatVm.AddSystemLog(
                $"Plan activo en RAM ({_planRegistry.ActivePlanFileName}) | " +
                $"Folio: {_planRegistry.ActiveFolio} | " +
                $"Nodos: {_planRegistry.NodeCount} | " +
                $"KDF: {_planRegistry.ActiveAlgorithm}");

            await _itdlController.StartAsync();
            RefreshMissionSummary();
        }
        catch (Exception ex)
        {
            ChatVm.AddSystemLog($"ERROR iniciando ITDL: {ex.Message}");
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

        string summary = $"FOLIO: {folio}  |  ID: {identity}  |  NODOS: {_planRegistry.NodeCount}";

        MainThread.BeginInvokeOnMainThread(() =>
        {
            MissionSummaryText = summary;
        });
    }
}