using System.Text.Json;
using SICOTAM.Mapping;
using SICOTAM.Models;

namespace SICOTAM.Services;

public sealed class OfflineVectorStorageService : IOfflineVectorStorageService
{
    private const string EnabledLayersPrefKey = "sicotam_offline_enabled_vector_layers";
    private readonly ITacticalLogService _logService;

    public string VectorsDirectory { get; }

    public OfflineVectorStorageService(ITacticalLogService logService)
    {
        _logService = logService ?? throw new ArgumentNullException(nameof(logService));
        VectorsDirectory = Path.Combine(FileSystem.AppDataDirectory, "offline_vectors");
        Directory.CreateDirectory(VectorsDirectory);
    }

    public IReadOnlyList<OfflineVectorLayerInfo> GetAvailableLayers()
    {
        Directory.CreateDirectory(VectorsDirectory);
        var layers = new List<OfflineVectorLayerInfo>();

        foreach (string path in Directory.EnumerateFiles(VectorsDirectory))
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".gpkg" or ".geojson" or ".json"))
                continue;

            try
            {
                layers.AddRange(OfflineVectorReader.InspectFile(path));
            }
            catch
            {
                // Ignora archivos dañados o incompletos
            }
        }

        return layers
            .OrderBy(l => l.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlySet<string> GetEnabledLayerKeys()
    {
        string raw = Preferences.Default.Get(EnabledLayersPrefKey, string.Empty);
        if (string.IsNullOrWhiteSpace(raw))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string[]? items = JsonSerializer.Deserialize<string[]>(raw);
            return items is { Length: > 0 }
                ? new HashSet<string>(items, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void SetLayerEnabled(string layerKey, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(layerKey))
            return;

        var set = new HashSet<string>(GetEnabledLayerKeys(), StringComparer.OrdinalIgnoreCase);
        if (enabled)
            set.Add(layerKey);
        else
            set.Remove(layerKey);

        SaveEnabledKeys(set);
    }

    public bool DeleteVectorFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        string fullPath = Path.Combine(VectorsDirectory, fileName);

        var set = new HashSet<string>(GetEnabledLayerKeys(), StringComparer.OrdinalIgnoreCase);
        set.RemoveWhere(k => k.StartsWith(fileName + "::", StringComparison.OrdinalIgnoreCase));
        SaveEnabledKeys(set);

        if (!File.Exists(fullPath))
            return false;

        try
        {
            File.Delete(fullPath);
            _logService.Log("MAP", $"Capa vectorial eliminada: {fileName}");
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<OfflineVectorImportResult> ImportVectorFileAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var customTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "*/*" } },
                { DevicePlatform.WinUI, new[] { ".gpkg", ".geojson" } }
            });

            FileResult? picked = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Seleccionar capa vectorial (.gpkg o .geojson)",
                FileTypes = customTypes
            });

            if (picked is null)
                return new OfflineVectorImportResult(false, true, "Selección cancelada.", []);

            string ext = Path.GetExtension(picked.FileName).ToLowerInvariant();
            if (ext is not (".gpkg" or ".geojson"))
            {
                return new OfflineVectorImportResult(
                    false,
                    false,
                    "Selecciona un archivo con extensión .gpkg o .geojson.",
                    []);
            }

            Directory.CreateDirectory(VectorsDirectory);
            string safeName = SanitizeFileName(picked.FileName);
            string targetPath = Path.Combine(VectorsDirectory, safeName);
            string tempPath = targetPath + ".tmp" + ext;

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

            IReadOnlyList<OfflineVectorLayerInfo> inspected;
            try
            {
                inspected = await Task.Run(() => OfflineVectorReader.InspectFile(tempPath), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                TryDeleteSilent(tempPath);
                return new OfflineVectorImportResult(false, false, $"Archivo inválido: {ex.Message}", []);
            }

            if (File.Exists(targetPath))
                File.Delete(targetPath);

            File.Move(tempPath, targetPath);

            IReadOnlyList<OfflineVectorLayerInfo> finalLayers = await Task.Run(
                () => OfflineVectorReader.InspectFile(targetPath),
                cancellationToken).ConfigureAwait(false);

            var enabledSet = new HashSet<string>(GetEnabledLayerKeys(), StringComparer.OrdinalIgnoreCase);
            foreach (OfflineVectorLayerInfo layer in finalLayers)
            {
                enabledSet.Add(layer.LayerKey);
            }

            SaveEnabledKeys(enabledSet);

            _logService.Log(
                "MAP",
                $"Vectorial cargado: {safeName} ({finalLayers.Count} capa(s))");

            return new OfflineVectorImportResult(
                true,
                false,
                $"'{safeName}' listo ({finalLayers.Count} capa(s) activada(s)).",
                finalLayers);
        }
        catch (OperationCanceledException)
        {
            return new OfflineVectorImportResult(false, true, "Importación cancelada.", []);
        }
        catch (Exception ex)
        {
            return new OfflineVectorImportResult(false, false, $"Error importando archivo vectorial: {ex.Message}", []);
        }
    }

    private static void SaveEnabledKeys(HashSet<string> keys)
    {
        string json = JsonSerializer.Serialize(keys.ToArray());
        Preferences.Default.Set(EnabledLayersPrefKey, json);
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
        }
    }
}