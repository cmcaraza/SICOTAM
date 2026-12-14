
/*
  Suscribe los eventos de IItdlController para dejar trazabilidad en vivo 
(con regulación de 5 s por id_tactico en TrackReceived para no saturar la vista de log mientras valida cada contacto)
 */

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Itzamna.Itdl;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using SICOTAM.Protocol;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public sealed partial class LogViewModel : ObservableObject
{
    private const int MaxVisibleEntries = 1000;
    private static readonly TimeSpan TrackLogInterval = TimeSpan.FromSeconds(5);

    private readonly ITacticalLogService _logService;
    private readonly IItdlController _itdlController;
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly ConcurrentDictionary<string, DateTime> _seenHeartbeatIps = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _lastTrackLogUtc = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<string> Entries { get; } = [];

    [ObservableProperty]
    private string _exportStatus = "Log volatil en RAM (se borra al cerrar la app).";

    public LogViewModel(
        ITacticalLogService logService,
        IItdlController itdlController,
        IPlanComnsRegistry planRegistry)
    {
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        _itdlController = itdlController ?? throw new ArgumentNullException(nameof(itdlController));
        _planRegistry = planRegistry ?? throw new ArgumentNullException(nameof(planRegistry));

        foreach (string existing in _logService.GetSnapshot())
        {
            Entries.Add(existing);
        }

        _logService.EntryAdded += OnLogEntryAdded;
        _logService.Cleared += OnLogCleared;

        _itdlController.StatusChanged += OnStatusChanged;
        _itdlController.HeartbeatReceived += OnHeartbeatReceived;
        _itdlController.ChatReceived += OnChatReceived;
        _itdlController.TrackReceived += OnTrackReceived;
        _itdlController.PoiReceived += OnPoiReceived;
        _itdlController.AoiReceived += OnAoiReceived;
    }

    public void ClearSessionState()
    {
        _seenHeartbeatIps.Clear();
        _lastTrackLogUtc.Clear();
        _logService.Clear();
        MainThread.BeginInvokeOnMainThread(() =>
            ExportStatus = "Log limpiado.");
    }

    [RelayCommand]
    private void ClearLog()
    {
        ClearSessionState();
    }

    [RelayCommand]
    private async Task ShareLogAsync()
    {
        if (_logService.Count == 0)
        {
            ExportStatus = "No hay eventos en el log para exportar.";
            return;
        }

        try
        {
            string rawFolio = string.IsNullOrWhiteSpace(_planRegistry.ActiveFolio)
                ? "SIN_FOLIO"
                : _planRegistry.ActiveFolio;

            string safeFolio = SanitizeFileName(rawFolio);
            string fileName = $"LOG_{safeFolio}_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
            string filePath = Path.Combine(FileSystem.CacheDirectory, fileName);

            string content = _logService.BuildExportText(rawFolio);
            await File.WriteAllTextAsync(filePath, content, Encoding.UTF8);

            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = $"Compartir Log SICOTAM ({rawFolio})",
                File = new ShareFile(filePath)
            });

            ExportStatus = $"Archivo listo: {fileName}";
        }
        catch (Exception ex)
        {
            ExportStatus = $"Error al exportar log: {ex.Message}";
        }
    }

    private void OnLogEntryAdded(string line)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Entries.Add(line);
            while (Entries.Count > MaxVisibleEntries)
            {
                Entries.RemoveAt(0);
            }
        });
    }

    private void OnLogCleared()
    {
        MainThread.BeginInvokeOnMainThread(() => Entries.Clear());
    }

    private void OnStatusChanged(string status) =>
        _logService.Log("ITDL", status);

    private void OnHeartbeatReceived(string nameCpa, string senderIp, byte[] idTactico)
    {
        bool isFirstContact = _seenHeartbeatIps.TryAdd(senderIp, DateTime.UtcNow);
        if (isFirstContact)
        {
            _logService.Log("HB", $"ENLACE ONLINE: {nameCpa} ({senderIp})");
        }
        else
        {
            _seenHeartbeatIps[senderIp] = DateTime.UtcNow;
        }
    }

    private void OnChatReceived(string nameCpa, string senderIp, TacticalChat chat)
    {
        int len = chat.Mensaje?.Length ?? 0;
        _logService.Log("RX-CHAT", $"De {nameCpa} ({senderIp}) | {len} chars");
    }

    private void OnTrackReceived(TacticalTrack track, string senderIp)
    {
        string idHex = FormatShortHex(track.IdTactico.ToByteArray());
        DateTime now = DateTime.UtcNow;

        if (_lastTrackLogUtc.TryGetValue(idHex, out DateTime last) && (now - last) < TrackLogInterval)
            return;

        _lastTrackLogUtc[idHex] = now;
        string label = string.IsNullOrWhiteSpace(track.CallSignTrack) ? idHex : track.CallSignTrack.Trim();
        _logService.Log(
            "RX-TRK",
            $"{label} ({senderIp}) | LAT:{track.LatTrack:F5} LON:{track.LonTrack:F5} ALT:{track.AltitudTrack:F0}");
    }

    private void OnPoiReceived(PointOfInterest poi, string senderIp)
    {
        string idHex = FormatShortHex(poi.IdTactico.ToByteArray());
        string name = string.IsNullOrWhiteSpace(poi.PoiName) ? idHex : poi.PoiName.Trim();
        _logService.Log(
            "RX-POI",
            $"{name} ({senderIp}) | LAT:{poi.PoiLatitude:F5} LON:{poi.PoiLongitude:F5}");
    }

    private void OnAoiReceived(AreaOfInterest aoi, string senderIp)
    {
        string idHex = FormatShortHex(aoi.IdTactico.ToByteArray());
        string desc = string.IsNullOrWhiteSpace(aoi.AoiDescription) ? idHex : aoi.AoiDescription.Trim();
        _logService.Log(
            "RX-AOI",
            $"{desc} ({senderIp}) | Pts:{aoi.AoiPoints} | WKB:{aoi.AoiCoordPoligon.Length} B | R:{aoi.Radius:F0}");
    }

    private static string FormatShortHex(byte[] bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return "NO_ID";

        string hex = Convert.ToHexString(bytes);
        return hex.Length > 8 ? hex[..8] : hex;
    }

    private static string SanitizeFileName(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input.Trim())
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return sb.Length == 0 ? "SIN_FOLIO" : sb.ToString();
    }
}