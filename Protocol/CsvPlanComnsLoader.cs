using System.Text;
using SICOTAM.KeyDerivation;
using SICOTAM.Models;

namespace SICOTAM.Protocol;

public sealed class CsvPlanComnsLoader : IPlanComnsLoader
{
    private readonly IItdlKeyDerivationService _kdfService;

    public CsvPlanComnsLoader(IItdlKeyDerivationService kdfService)
    {
        _kdfService = kdfService ?? throw new ArgumentNullException(nameof(kdfService));
    }

    public Task<PlanComnsLoadResult> LoadFromCsvAsync(
        Stream csvStream,
        CancellationToken cancellationToken = default)
    {
        if (csvStream is null)
            return Task.FromResult(Fail("El flujo del archivo CSV es nulo."));

        // PBKDF2 con 200,000 iteraciones corre fuera del hilo de interfaz gráfica
        return Task.Run(() => ParseAndDerive(csvStream, cancellationToken), cancellationToken);
    }

    private PlanComnsLoadResult ParseAndDerive(Stream csvStream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            csvStream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);

        // 1. Localizar la primera línea no vacía (encabezado)
        string? headerLine = null;
        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? candidate = reader.ReadLine();
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                headerLine = candidate;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(headerLine))
            return Fail("El archivo CSV está vacío.");

        if (headerLine.StartsWith('\uFEFF'))
            headerLine = headerLine[1..];

        string[] headers = headerLine.Split(',');

        int idxNameCpa = -1;
        int idxIpRadio = -1;
        int idxIpHost = -1;
        int idxRol = -1;
        int idxMissionKey = -1;
        int idxP2pKey = -1;
        int idxFolio = -1;
        int idxIpWan = -1;
        int idxModoComns = -1;

        for (int i = 0; i < headers.Length; i++)
        {
            string col = headers[i].Trim().ToLowerInvariant();
            switch (col)
            {
                case "name_cpa":
                    idxNameCpa = i;
                    break;
                case "ip_radio":
                    idxIpRadio = i;
                    break;
                case "ip_host":
                    idxIpHost = i;
                    break;
                case "rol":
                    idxRol = i;
                    break;
                case "mision_key_global":
                case "mission_key_global":
                    idxMissionKey = i;
                    break;
                case "p2p_key":
                    idxP2pKey = i;
                    break;
                case "folio_mision":
                    idxFolio = i;
                    break;
                case "ip_wan":
                    idxIpWan = i;
                    break;
                case "modo_comns":
                    idxModoComns = i;
                    break;
            }
        }

        if (idxNameCpa < 0 || idxIpRadio < 0 || idxIpHost < 0 || idxRol < 0 ||
            idxMissionKey < 0 || idxP2pKey < 0 || idxFolio < 0)
        {
            return Fail(
                "Encabezado CSV inválido. Se requieren: name_cpa, ip_radio, ip_host, rol, mision_key_global, p2p_key, folio_mision.");
        }

        int maxRequiredIndex = new[]
        {
            idxNameCpa, idxIpRadio, idxIpHost, idxRol, idxMissionKey, idxP2pKey, idxFolio
        }.Max();

        // 2. Leer y validar todas las filas ANTES de invertir CPU en PBKDF2
        var rawRows = new List<ParsedCsvRow>();
        var seenIpHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIpWans = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? expectedMissionSecret = null;
        string? expectedFolio = null;
        int lineNumber = 1;

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? line = reader.ReadLine();
            lineNumber++;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] fields = line.Split(',');
            if (fields.Length <= maxRequiredIndex)
                return Fail($"Error en línea {lineNumber} del CSV: número insuficiente de columnas.");

            string nameCpa = ItdlKeyPolicy.NormalizeUnitName(fields[idxNameCpa]);
            string ipRadio = fields[idxIpRadio].Trim();
            string ipHost = fields[idxIpHost].Trim();
            string rol = fields[idxRol].Trim().ToUpperInvariant();
            string missionSecret = ItdlKeyPolicy.NormalizeSecret(fields[idxMissionKey]);
            string p2pSecret = ItdlKeyPolicy.NormalizeSecret(fields[idxP2pKey]);
            string folioMision = ItdlKeyPolicy.SanitizeFolioMision(fields[idxFolio]);

            if (string.IsNullOrEmpty(nameCpa) || string.IsNullOrEmpty(ipRadio) ||
                string.IsNullOrEmpty(ipHost) || string.IsNullOrEmpty(rol) ||
                string.IsNullOrEmpty(missionSecret) || string.IsNullOrEmpty(p2pSecret) ||
                string.IsNullOrEmpty(folioMision))
            {
                return Fail($"Error en línea {lineNumber} del CSV: existen campos obligatorios vacíos.");
            }

            if (!IsValidIpv4(ipRadio) || !IsValidIpv4(ipHost))
                return Fail($"Error en línea {lineNumber} del CSV: dirección IPv4 inválida ({ipRadio} / {ipHost}).");

            if (!seenIpHosts.Add(ipHost))
                return Fail($"Error en línea {lineNumber} del CSV: ip_host duplicada ({ipHost}).");

            string ipWan = (idxIpWan >= 0 && idxIpWan < fields.Length)
                ? fields[idxIpWan].Trim()
                : string.Empty;

            if (!string.IsNullOrEmpty(ipWan))
            {
                if (!IsValidIpv4(ipWan))
                    return Fail($"Error en línea {lineNumber} del CSV: dirección ip_wan inválida ({ipWan}).");

                if (!seenIpWans.Add(ipWan))
                    return Fail($"Error en línea {lineNumber} del CSV: ip_wan duplicada ({ipWan}).");
            }

            string rawModoComns = (idxModoComns >= 0 && idxModoComns < fields.Length)
                ? fields[idxModoComns].Trim()
                : string.Empty;

            if (!TryNormalizeModoComns(rawModoComns, out string modoComns))
            {
                return Fail(
                    $"Error en línea {lineNumber} del CSV: modo_comns inválido ('{rawModoComns}'). " +
                    "Valores válidos: RF, WAN, RF_WAN, RF/WAN, WAN_HUB_1, WAN_HUB_2, RF/WAN_HUB_1, RF/WAN_HUB_2.");
            }

            if (expectedMissionSecret is null)
            {
                expectedMissionSecret = missionSecret;
                expectedFolio = folioMision;
            }
            else
            {
                if (!string.Equals(missionSecret, expectedMissionSecret, StringComparison.Ordinal))
                    return Fail($"Error en línea {lineNumber} del CSV: mision_key_global difiere del resto del plan.");

                if (!string.Equals(folioMision, expectedFolio, StringComparison.Ordinal))
                    return Fail($"Error en línea {lineNumber} del CSV: folio_mision ({folioMision}) difiere del resto del plan ({expectedFolio}).");
            }

            rawRows.Add(new ParsedCsvRow(nameCpa, ipRadio, ipHost, rol, p2pSecret, ipWan, modoComns));
        }

        if (rawRows.Count == 0 || expectedMissionSecret is null || expectedFolio is null)
            return Fail("El archivo CSV no contiene registros de radios válidos.");

        // 3. Derivar la llave global de misión UNA sola vez por plan
        string missionSalt = ItdlKeyPolicy.BuildMissionSalt(expectedFolio);
        byte[] missionKey = _kdfService.DeriveKey(
            expectedMissionSecret,
            missionSalt,
            ItdlConstants.KeySizeBytes);

        if (missionKey.Length != ItdlConstants.KeySizeBytes)
            return Fail("Error crítico al derivar la llave global de misión.");

        // 4. Derivar p2p_key e id_tactico por cada nodo
        var nodes = new List<TacticalNode>(rawRows.Count);

        foreach (var row in rawRows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string p2pSalt = ItdlKeyPolicy.BuildP2pSalt(row.NameCpa, expectedFolio);
            byte[] p2pKey = _kdfService.DeriveKey(
                row.P2pSecret,
                p2pSalt,
                ItdlConstants.KeySizeBytes);

            if (p2pKey.Length != ItdlConstants.KeySizeBytes)
                return Fail($"Error crítico al derivar p2p_key para el nodo {row.NameCpa}.");

            byte[] idTactico = ItdlKeyPolicy.ComputeTacticalId(row.NameCpa, row.IpRadio, row.IpHost);

            nodes.Add(new TacticalNode(
                row.NameCpa,
                idTactico,
                row.IpRadio,
                row.IpHost,
                row.Role,
                missionKey.ToArray(),
                p2pKey,
                row.IpWan,
                row.ModoComns));
        }

        // Log seguro: nunca expone llaves derivadas en consola
        System.Diagnostics.Debug.WriteLine(
            $"[PlanComns] Plan cargado exitosamente | KDF: {_kdfService.AlgorithmName} | Folio: {expectedFolio} | Nodos: {nodes.Count}");

        return new PlanComnsLoadResult(
            true,
            nodes,
            expectedFolio,
            _kdfService.AlgorithmName);
    }

    private PlanComnsLoadResult Fail(string message) =>
        new(false, [], string.Empty, _kdfService.AlgorithmName, message);

    private static bool IsValidIpv4(string ip)
    {
        string[] octets = ip.Split('.');
        if (octets.Length != 4)
            return false;

        foreach (string part in octets)
        {
            if (part.Length is 0 or > 3)
                return false;
            if (part.Length > 1 && part[0] == '0')
                return false;
            if (!int.TryParse(part, out int value) || value < 0 || value > 255)
                return false;
        }

        return true;
    }

    private static bool TryNormalizeModoComns(string rawValue, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            normalized = "RF";
            return true;
        }

        string upper = rawValue.Trim().ToUpperInvariant();
        switch (upper)
        {
            case "RF":
                normalized = "RF";
                return true;
            case "WAN":
                normalized = "WAN";
                return true;
            case "RF_WAN":
            case "RF/WAN":
                normalized = "RF_WAN";
                return true;
            case "WAN_HUB_1":
                normalized = "WAN_HUB_1";
                return true;
            case "WAN_HUB_2":
                normalized = "WAN_HUB_2";
                return true;
            case "RF/WAN_HUB_1":
            case "RF_WAN_HUB_1":
                normalized = "RF/WAN_HUB_1";
                return true;
            case "RF/WAN_HUB_2":
            case "RF_WAN_HUB_2":
                normalized = "RF/WAN_HUB_2";
                return true;
            default:
                normalized = string.Empty;
                return false;
        }
    }

    private sealed record ParsedCsvRow(
        string NameCpa,
        string IpRadio,
        string IpHost,
        string Role,
        string P2pSecret,
        string IpWan,
        string ModoComns);
}