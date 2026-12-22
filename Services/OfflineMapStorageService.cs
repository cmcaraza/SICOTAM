using SICOTAM.Mapping;
using SICOTAM.Models;

namespace SICOTAM.Services;

public sealed class OfflineMapStorageService : IOfflineMapStorageService
{
    private const string ActiveMapPrefKey = "sicotam_offline_active_map";
    private const string OsmFallbackPrefKey = "sicotam_offline_osm_enabled";

    private readonly ITacticalLogService _logService;

    public string MapsDirectory { get; }

    public string? ActiveMapFileName =>
        Preferences.Default.Get<string?>(ActiveMapPrefKey, null);

    public bool IsOsmFallbackEnabled
    {
        get => Preferences.Default.Get(OsmFallbackPrefKey, true);
        set => Preferences.Default.Set(OsmFallbackPrefKey, value);
    }

    public OfflineMapStorageService(ITacticalLogService logService)
    {
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        MapsDirectory = Path.Combine(FileSystem.AppDataDirectory, "offline_maps");
        Directory.CreateDirectory(MapsDirectory);
    }

    public IReadOnlyList<OfflineMapInfo> GetAvailableMaps()
    {
        Directory.CreateDirectory(MapsDirectory);
        var list = new List<OfflineMapInfo>();

        foreach (string path in Directory.EnumerateFiles(MapsDirectory, "*.mbtiles"))
        {
            try
            {
                list.Add(SqliteMbTilesTileSource.InspectFile(path));
            }
            catch
            {
                // Ignora archivos corruptos o incompletos
            }
        }

        return list
            .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public OfflineMapInfo? GetActiveMap()
    {
        string? active = ActiveMapFileName;
        if (string.IsNullOrWhiteSpace(active))
            return null;

        string fullPath = Path.Combine(MapsDirectory, active);
        if (!File.Exists(fullPath))
        {
            Preferences.Default.Remove(ActiveMapPrefKey);
            return null;
        }

        try
        {
            return SqliteMbTilesTileSource.InspectFile(fullPath);
        }
        catch
        {
            return null;
        }
    }

    public void SetActiveMap(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            Preferences.Default.Remove(ActiveMapPrefKey);
            return;
        }

        Preferences.Default.Set(ActiveMapPrefKey, fileName);
    }

    public bool DeleteMap(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        string fullPath = Path.Combine(MapsDirectory, fileName);
        if (string.Equals(ActiveMapFileName, fileName, StringComparison.OrdinalIgnoreCase))
        {
            Preferences.Default.Remove(ActiveMapPrefKey);
        }

        if (!File.Exists(fullPath))
            return false;

        try
        {
            File.Delete(fullPath);
            _logService.Log("MAP", $"Mapa offline eliminado: {fileName}");
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<OfflineMapImportResult> ImportMbTilesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var customTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "*/*" } },
                { DevicePlatform.WinUI, new[] { ".mbtiles" } }
            });

            FileResult? picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Seleccionar cartografía offline (.mbtiles)",
                FileTypes = customTypes
            });

            if (picked is null)
                return new OfflineMapImportResult(false, true, "Selección cancelada.");

            if (!picked.FileName.EndsWith(".mbtiles", StringComparison.OrdinalIgnoreCase))
                return new OfflineMapImportResult(false, false, "Selecciona un archivo con extensión .mbtiles.");

            Directory.CreateDirectory(MapsDirectory);
            string safeName = SanitizeFileName(picked.FileName);
            string targetPath = Path.Combine(MapsDirectory, safeName);
            string tempPath = targetPath + ".tmp";

            await Task.Run(async () =>
            {
                await using Stream src = await picked.OpenReadAsync().ConfigureAwait(false);
                await using var dst = new FileStream(
                    tempPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);

                await src.CopyToAsync(dst, 81920, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);

            // Valida estructura MBTiles antes de reemplazar
            OfflineMapInfo info;
            try
            {
                info = SqliteMbTilesTileSource.InspectFile(tempPath);
            }
            catch (Exception ex)
            {
                TryDeleteSilent(tempPath);
                return new OfflineMapImportResult(false, false, $"Archivo inválido: {ex.Message}");
            }

            if (File.Exists(targetPath))
                File.Delete(targetPath);

            File.Move(tempPath, targetPath);

            OfflineMapInfo finalInfo = SqliteMbTilesTileSource.InspectFile(targetPath);
            SetActiveMap(finalInfo.FileName);
            IsOsmFallbackEnabled = false; // OPSEC: apaga OSM automáticamente al activar mapa offline

            _logService.Log("MAP", $"MBTiles cargado: {finalInfo.DisplayName} ({finalInfo.SummaryLine})");

            return new OfflineMapImportResult(
                true,
                false,
                $"Mapa '{finalInfo.DisplayName}' listo ({finalInfo.SummaryLine}).",
                finalInfo);
        }
        catch (OperationCanceledException)
        {
            return new OfflineMapImportResult(false, true, "Importación cancelada.");
        }
        catch (Exception ex)
        {
            return new OfflineMapImportResult(false, false, $"Error importando MBTiles: {ex.Message}");
        }
    }

    private static string SanitizeFileName(string rawName)
    {
        string name = Path.GetFileName(rawName);
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        return name;
    }

    private static void TryDeleteSilent(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignorado
        }
    }
}