using SICOTAM.Protocol;

namespace SICOTAM.ViewModels;

public sealed class MainViewModel
{
    private readonly IPlanComnsLoader _planLoader;
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly IItdlController _itdlController;
    private int _itdlInitialized;

    public MapViewModel MapVm { get; }
    public ChatViewModel ChatVm { get; }

    public MainViewModel(
        MapViewModel mapVm,
        ChatViewModel chatVm,
        IPlanComnsLoader planLoader,
        IPlanComnsRegistry planRegistry,
        IItdlController itdlController)
    {
        MapVm = mapVm;
        ChatVm = chatVm;
        _planLoader = planLoader;
        _planRegistry = planRegistry;
        _itdlController = itdlController;
    }

    public async Task InitializeItdlAsync()
    {
        if (Interlocked.Exchange(ref _itdlInitialized, 1) == 1)
            return;

        try
        {
            ChatVm.AddSystemLog("Cargando Plan de Comunicaciones (PBKDF2-HMAC-SHA256)...");

            await using Stream csvStream = await FileSystem.OpenAppPackageFileAsync("plan_comns_prueba_A.csv");
            PlanComnsLoadResult result = await _planLoader.LoadFromCsvAsync(csvStream);

            if (!result.Success)
            {
                ChatVm.AddSystemLog($"ERROR CSV: {result.ErrorMessage}");
                return;
            }

            _planRegistry.LoadNodes(result.Nodes);
            ChatVm.AddSystemLog(
                $"Plan cargado | KDF: {result.AlgorithmName} | Folio: {result.FolioSanitizado} | Nodos: {result.Nodes.Count}");

#if DEBUG
            VerifyAgainstMysqlVectors();
#endif

            await _itdlController.StartAsync();
        }
        catch (Exception ex)
        {
            ChatVm.AddSystemLog($"ERROR iniciando ITDL: {ex.Message}");
        }
    }

#if DEBUG
    private void VerifyAgainstMysqlVectors()
    {
        // Vectores exactos verificados en MySQL (Plan A - MISION02122026)
        const string expectedMissionHex = "E2C6755CA3581BF1963300F420A648580587E9DC00B20AD2823C8C28F4EEF68B";
        const string expectedSicotamP2p = "16A44B7BD75EF01449C5D4F9A4F6EB2C75F97B87698955DAD002CA763B16CEDD";
        const string expectedSicotamId = "B0D1CA05322DDDF7F61188D82BFD87E8AEC8F09B3D6C0AFF6FC3CA78A40628DD";

        byte[]? mKey = _planRegistry.GetMissionKeyForIp("192.168.209.3");
        byte[]? p2p = _planRegistry.GetP2pKeyForIp("192.168.209.3");
        byte[]? id = _planRegistry.GetIdTacticoForIp("192.168.209.3");

        bool mKeyOk = mKey is not null && Convert.ToHexString(mKey) == expectedMissionHex;
        bool p2pOk = p2p is not null && Convert.ToHexString(p2p) == expectedSicotamP2p;
        bool idOk = id is not null && Convert.ToHexString(id) == expectedSicotamId;

        string summary = $"[AUTO-CHECK MySQL] MissionKey:{(mKeyOk ? "OK" : "FAIL")} | P2P:{(p2pOk ? "OK" : "FAIL")} | IdTactico:{(idOk ? "OK" : "FAIL")}";
        System.Diagnostics.Debug.WriteLine(summary);
        ChatVm.AddSystemLog(summary);
    }
#endif
}