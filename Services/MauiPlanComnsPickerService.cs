using Microsoft.Maui.Storage;

namespace SICOTAM.Services;

public sealed class MauiPlanComnsPickerService : IPlanComnsPickerService
{
    public async Task<PickedPlanFile> PickCsvInMemoryAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // En Android 14/15 los .csv transferidos por USB suelen clasificarse como octet-stream;
            // habilitamos */* en Android y validamos estrictamente extensión .csv + estructura en C#.
            var csvFileType = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, new[] { "*/*" } },
                { DevicePlatform.WinUI, new[] { ".csv" } },
                { DevicePlatform.iOS, new[] { "public.comma-separated-values-text", "public.plain-text" } },
                { DevicePlatform.MacCatalyst, new[] { "public.comma-separated-values-text", "public.plain-text" } }
            });

            FileResult? result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Seleccionar Plan de Comunicaciones (.csv)",
                FileTypes = csvFileType
            });

            if (result is null)
            {
                return new PickedPlanFile(
                    false,
                    true,
                    string.Empty,
                    [],
                    "Selección cancelada. Debes cargar un Plan de Comunicaciones (.csv) para ingresar.");
            }

            if (!result.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                return new PickedPlanFile(
                    false,
                    false,
                    result.FileName,
                    [],
                    $"Archivo inválido ('{result.FileName}'). Selecciona un archivo con extensión .csv.");
            }

            await using Stream sourceStream = await result.OpenReadAsync();
            using var memoryBuffer = new MemoryStream();
            await sourceStream.CopyToAsync(memoryBuffer, cancellationToken);

            byte[] bytes = memoryBuffer.ToArray();
            if (bytes.Length == 0)
            {
                return new PickedPlanFile(
                    false,
                    false,
                    result.FileName,
                    [],
                    "El archivo CSV seleccionado está vacío.");
            }

            return new PickedPlanFile(true, false, result.FileName, bytes, string.Empty);
        }
        catch (Exception ex)
        {
            return new PickedPlanFile(
                false,
                false,
                string.Empty,
                [],
                $"Error al leer el archivo: {ex.Message}");
        }
    }
}