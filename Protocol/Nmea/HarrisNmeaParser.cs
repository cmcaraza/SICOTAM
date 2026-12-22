using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SICOTAM.Protocol.Nmea;

public static class HarrisNmeaParser
{
    public static HarrisNmeaParseResult Parse(ReadOnlySpan<byte> datagram, string senderIp)
    {
        if (datagram.Length < 12)
            return new HarrisNmeaParseResult(false, null, "Datagrama NMEA demasiado corto.");

        string extractedNameCpa = string.Empty;
        var sentences = new List<string>(2);

        // 1. Intento principal: envoltorio TLV Big-Endian del Harris Falcon III
        //    [TotalLen (2B)] + [BlockLen (2B) + Data] + ...
        if (TryExtractHarrisTlvBlocks(datagram, out string tlvName, out List<string> tlvSentences))
        {
            extractedNameCpa = tlvName;
            sentences.AddRange(tlvSentences);
        }

        // 2. Respaldo tolerante: extracción directa de cualquier sentencia $...*XX en el buffer
        if (sentences.Count == 0)
        {
            ExtractFallbackSentences(datagram, sentences);
            if (string.IsNullOrWhiteSpace(extractedNameCpa))
            {
                extractedNameCpa = ExtractFallbackNameCpa(datagram);
            }
        }

        if (sentences.Count == 0)
            return new HarrisNmeaParseResult(false, null, "No se encontró sentencia NMEA válida.");

        HarrisNmeaFix? rmcFix = null;
        HarrisNmeaFix? ggaFix = null;
        string lastError = "Sentencia NMEA no soportada o inválida.";

        foreach (string rawSentence in sentences)
        {
            if (!VerifyChecksum(rawSentence))
            {
                lastError = "Checksum XOR NMEA inválido.";
                continue;
            }

            string body = rawSentence[1..rawSentence.IndexOf('*')];
            string[] fields = body.Split(',');
            if (fields.Length < 6)
                continue;

            string sentenceId = fields[0].Trim().ToUpperInvariant();

            if (sentenceId is "GPRMC" or "GNRMC")
            {
                if (TryParseRmc(fields, extractedNameCpa, senderIp, rawSentence, out var fix, out string err))
                {
                    rmcFix = fix;
                }
                else
                {
                    lastError = err;
                }
            }
            else if (sentenceId is "GPGGA" or "GNGGA")
            {
                if (TryParseGga(fields, extractedNameCpa, senderIp, rawSentence, out var fix, out string err))
                {
                    ggaFix = fix;
                }
                else
                {
                    lastError = err;
                }
            }
        }

        // Si llegaron RMC y GGA en el mismo datagrama, fusionar altitud MSL en el fix RMC
        if (rmcFix is not null && ggaFix is not null)
        {
            HarrisNmeaFix merged = rmcFix with
            {
                AltitudeMeters = ggaFix.AltitudeMeters ?? rmcFix.AltitudeMeters
            };
            return new HarrisNmeaParseResult(true, merged, string.Empty);
        }

        if (rmcFix is not null)
            return new HarrisNmeaParseResult(true, rmcFix, string.Empty);

        if (ggaFix is not null)
            return new HarrisNmeaParseResult(true, ggaFix, string.Empty);

        return new HarrisNmeaParseResult(false, null, lastError);
    }

    private static bool TryExtractHarrisTlvBlocks(
        ReadOnlySpan<byte> datagram,
        out string nameCpa,
        out List<string> sentences)
    {
        nameCpa = string.Empty;
        sentences = [];

        ushort declaredTotalLen = BinaryPrimitives.ReadUInt16BigEndian(datagram[..2]);
        if (declaredTotalLen < 8 || declaredTotalLen > datagram.Length)
            return false;

        int offset = 2;
        while (offset + 2 <= declaredTotalLen)
        {
            ushort blockLen = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(offset, 2));
            if (blockLen < 3 || offset + blockLen > declaredTotalLen)
                return false;

            ReadOnlySpan<byte> payload = datagram.Slice(offset + 2, blockLen - 2);
            string text = Encoding.ASCII.GetString(payload).Trim('\0', '\r', '\n', ' ');

            if (text.StartsWith('$'))
            {
                int starIdx = text.IndexOf('*');
                if (starIdx > 0 && starIdx + 3 <= text.Length)
                {
                    sentences.Add(text[..(starIdx + 3)]);
                }
            }
            else if (string.IsNullOrWhiteSpace(nameCpa) && IsValidNameCpaToken(text))
            {
                nameCpa = text;
            }

            offset += blockLen;
        }

        return sentences.Count > 0;
    }

    private static void ExtractFallbackSentences(ReadOnlySpan<byte> datagram, List<string> target)
    {
        string ascii = Encoding.ASCII.GetString(datagram);
        int cursor = 0;

        while (cursor < ascii.Length)
        {
            int start = ascii.IndexOf('$', cursor);
            if (start < 0)
                break;

            int star = ascii.IndexOf('*', start + 1);
            if (star < 0 || star + 3 > ascii.Length)
                break;

            string candidate = ascii.Substring(start, (star + 3) - start);
            target.Add(candidate);
            cursor = star + 3;
        }
    }

    private static string ExtractFallbackNameCpa(ReadOnlySpan<byte> datagram)
    {
        string ascii = Encoding.ASCII.GetString(datagram);
        int star = ascii.LastIndexOf('*');
        if (star >= 0 && star + 3 < ascii.Length)
        {
            string trailing = ascii[(star + 3)..];
            string cleaned = new string(trailing.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
            if (IsValidNameCpaToken(cleaned))
                return cleaned;
        }

        return string.Empty;
    }

    private static bool TryParseRmc(
        string[] fields,
        string nameCpa,
        string senderIp,
        string rawSentence,
        out HarrisNmeaFix? fix,
        out string error)
    {
        fix = null;
        error = string.Empty;

        // $GPRMC,hhmmss,A,llll.llll,N,yyyyy.yyyy,W,spd,cog,ddmmyy,mag,E*cs
        if (fields.Length < 10)
        {
            error = "Trama RMC incompleta.";
            return false;
        }

        if (!string.Equals(fields[2].Trim(), "A", StringComparison.OrdinalIgnoreCase))
        {
            error = "Fix RMC sin señal válida (estado V).";
            return false;
        }

        if (!TryParseNmeaCoordinate(fields[3], fields[4], isLongitude: false, out double lat) ||
            !TryParseNmeaCoordinate(fields[5], fields[6], isLongitude: true, out double lon))
        {
            error = "Coordenadas RMC inválidas.";
            return false;
        }

        double? speedKnots = TryParseOptionalDouble(fields[7]);
        double? courseDeg = TryParseOptionalDouble(fields[8]);
        DateTime utcTime = ParseNmeaUtcDateTime(fields[1], fields[9]);

        fix = new HarrisNmeaFix(
            NameCpa: nameCpa,
            SentenceType: fields[0].Trim().ToUpperInvariant(),
            Latitude: lat,
            Longitude: lon,
            AltitudeMeters: null,
            SpeedKnots: speedKnots,
            CourseDegrees: courseDeg,
            UtcTimestamp: utcTime,
            SenderIp: senderIp,
            RawSentence: rawSentence);

        return true;
    }

    private static bool TryParseGga(
        string[] fields,
        string nameCpa,
        string senderIp,
        string rawSentence,
        out HarrisNmeaFix? fix,
        out string error)
    {
        fix = null;
        error = string.Empty;

        // $GPGGA,hhmmss,llll.llll,N,yyyyy.yyyy,W,quality,sats,hdop,alt,M,...*cs
        if (fields.Length < 10)
        {
            error = "Trama GGA incompleta.";
            return false;
        }

        if (!int.TryParse(fields[6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int quality) ||
            quality <= 0)
        {
            error = "Fix GGA sin señal GPS (calidad 0).";
            return false;
        }

        if (!TryParseNmeaCoordinate(fields[2], fields[3], isLongitude: false, out double lat) ||
            !TryParseNmeaCoordinate(fields[4], fields[5], isLongitude: true, out double lon))
        {
            error = "Coordenadas GGA inválidas.";
            return false;
        }

        double? altitudeMeters = TryParseOptionalDouble(fields[9]);
        DateTime utcTime = ParseNmeaUtcDateTime(fields[1], dateDdMmYy: null);

        fix = new HarrisNmeaFix(
            NameCpa: nameCpa,
            SentenceType: fields[0].Trim().ToUpperInvariant(),
            Latitude: lat,
            Longitude: lon,
            AltitudeMeters: altitudeMeters,
            SpeedKnots: null,
            CourseDegrees: null,
            UtcTimestamp: utcTime,
            SenderIp: senderIp,
            RawSentence: rawSentence);

        return true;
    }

    public static bool VerifyChecksum(string sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence) || sentence[0] != '$')
            return false;

        int starIndex = sentence.IndexOf('*');
        if (starIndex <= 1 || starIndex + 3 > sentence.Length)
            return false;

        byte computed = 0;
        for (int i = 1; i < starIndex; i++)
        {
            computed ^= (byte)sentence[i];
        }

        ReadOnlySpan<char> hexSpan = sentence.AsSpan(starIndex + 1, 2);
        return byte.TryParse(hexSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte expected)
               && computed == expected;
    }

    private static bool TryParseNmeaCoordinate(
        string rawValue,
        string hemisphere,
        bool isLongitude,
        out double decimalDegrees)
    {
        decimalDegrees = 0;

        string clean = (rawValue ?? string.Empty).Trim();
        string hemi = (hemisphere ?? string.Empty).Trim().ToUpperInvariant();
        int degDigits = isLongitude ? 3 : 2;

        if (clean.Length < degDigits + 2)
            return false;

        if (!int.TryParse(clean[..degDigits], NumberStyles.Integer, CultureInfo.InvariantCulture, out int degrees))
            return false;

        if (!double.TryParse(clean[degDigits..], NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes))
            return false;

        if (minutes is < 0 or >= 60.0)
            return false;

        double result = degrees + (minutes / 60.0);

        if (isLongitude)
        {
            if (hemi == "W") result = -result;
            else if (hemi != "E") return false;

            if (result is < -180.0 or > 180.0) return false;
        }
        else
        {
            if (hemi == "S") result = -result;
            else if (hemi != "N") return false;

            if (result is < -85.0511 or > 85.0511) return false;
        }

        decimalDegrees = result;
        return true;
    }

    private static double? TryParseOptionalDouble(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double val)
            ? val
            : null;
    }

    private static DateTime ParseNmeaUtcDateTime(string timeHhMmSs, string? dateDdMmYy)
    {
        DateTime now = DateTime.UtcNow;

        int hour = now.Hour;
        int minute = now.Minute;
        int second = now.Second;

        string t = (timeHhMmSs ?? string.Empty).Trim();
        if (t.Length >= 6 &&
            int.TryParse(t[..2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hh) &&
            int.TryParse(t.Substring(2, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mm) &&
            int.TryParse(t.Substring(4, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ss) &&
            hh is >= 0 and <= 23 && mm is >= 0 and <= 59 && ss is >= 0 and <= 59)
        {
            hour = hh;
            minute = mm;
            second = ss;
        }

        int year = now.Year;
        int month = now.Month;
        int day = now.Day;

        string d = (dateDdMmYy ?? string.Empty).Trim();
        if (d.Length == 6 &&
            int.TryParse(d[..2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dd) &&
            int.TryParse(d.Substring(2, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mo) &&
            int.TryParse(d.Substring(4, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int yy))
        {
            int fullYear = 2000 + yy;
            if (mo is >= 1 and <= 12 && dd >= 1 && dd <= DateTime.DaysInMonth(fullYear, mo))
            {
                year = fullYear;
                month = mo;
                day = dd;
            }
        }

        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc);
    }

    private static bool IsValidNameCpaToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length is < 2 or > 32)
            return false;

        foreach (char c in value)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-'))
                return false;
        }

        return true;
    }
}