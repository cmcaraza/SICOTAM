using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SICOTAM.KeyDerivation;

public static class ItdlKeyPolicy
{
    private const string DomainPrefixMission = "ITDL-MISSION|";
    private const string DomainPrefixP2p = "ITDL-P2P|";

    public static string NormalizeSecret(string? rawSecret) =>
        string.IsNullOrEmpty(rawSecret) ? string.Empty : rawSecret.Trim();

    public static string NormalizeUnitName(string? rawNameCpa) =>
        string.IsNullOrEmpty(rawNameCpa) ? string.Empty : rawNameCpa.Trim().ToUpperInvariant();

    public static string SanitizeFolioMision(string? rawFolio)
    {
        if (string.IsNullOrWhiteSpace(rawFolio))
            return string.Empty;

        // Descompone diacríticos (NFD), elimina acentos y espacios, y normaliza a MAYÚSCULAS
        string decomposed = rawFolio.Normalize(NormalizationForm.FormD);
        var clean = new StringBuilder(decomposed.Length);

        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsWhiteSpace(ch))
                continue;

            clean.Append(char.ToUpperInvariant(ch));
        }

        return clean.ToString();
    }

    public static string BuildMissionSalt(string? rawFolio)
    {
        string cleanFolio = SanitizeFolioMision(rawFolio);
        return string.IsNullOrEmpty(cleanFolio)
            ? string.Empty
            : DomainPrefixMission + cleanFolio;
    }

    public static string BuildP2pSalt(string? rawNameCpa, string? rawFolio)
    {
        string cleanUnit = NormalizeUnitName(rawNameCpa);
        string cleanFolio = SanitizeFolioMision(rawFolio);

        if (string.IsNullOrEmpty(cleanUnit) || string.IsNullOrEmpty(cleanFolio))
            return string.Empty;

        return $"{DomainPrefixP2p}{cleanUnit}|{cleanFolio}";
    }

    public static byte[] ComputeTacticalId(string nameCpa, string ipRadio, string ipHost)
    {
        string normalized = $"{NormalizeUnitName(nameCpa)}|{ipRadio.Trim()}|{ipHost.Trim()}";
        return SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
    }
}