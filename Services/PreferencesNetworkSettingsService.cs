using System.Net;
using System.Net.Sockets;
using Microsoft.Maui.Storage;
using SICOTAM.Protocol;

namespace SICOTAM.Services;

public sealed class PreferencesNetworkSettingsService : INetworkSettingsService
{
    public const string DefaultMulticastIp = "239.168.20.2";
    public const int DefaultPort = 5005;
    public const int DefaultTtl = 32;
    public const int DefaultHeartbeatMs = 1000;
    public const int DefaultHarrisNmeaPort = 10011;

    private const string KeyMulticastIp = "itdl_multicast_ip";
    private const string KeyPort = "itdl_port";
    private const string KeyTtl = "itdl_ttl";
    private const string KeyHeartbeatMs = "itdl_heartbeat_ms";
    private const string KeyHarrisNmeaPort = "harris_nmea_port";

    public event Action? SettingsChanged;

    public ItdlNetworkOptions CurrentOptions { get; }

    public PreferencesNetworkSettingsService(ItdlNetworkOptions options)
    {
        CurrentOptions = options ?? throw new ArgumentNullException(nameof(options));
        LoadIntoOptions();
    }

    public void LoadIntoOptions()
    {
        CurrentOptions.MulticastAddress = Preferences.Default.Get(KeyMulticastIp, DefaultMulticastIp);
        CurrentOptions.Port = Preferences.Default.Get(KeyPort, DefaultPort);
        CurrentOptions.MulticastTtl = Preferences.Default.Get(KeyTtl, DefaultTtl);
        CurrentOptions.HeartbeatIntervalMs = Preferences.Default.Get(KeyHeartbeatMs, DefaultHeartbeatMs);
        CurrentOptions.HarrisNmeaPort = Preferences.Default.Get(KeyHarrisNmeaPort, DefaultHarrisNmeaPort);
    }

    public bool TryValidateAndSave(
        string multicastIp,
        int port,
        int ttl,
        int heartbeatMs,
        int harrisNmeaPort,
        out string errorMessage)
    {
        string cleanIp = (multicastIp ?? string.Empty).Trim();

        if (!IPAddress.TryParse(cleanIp, out IPAddress? parsedIp) ||
            parsedIp.AddressFamily != AddressFamily.InterNetwork)
        {
            errorMessage = "La dirección Multicast debe ser una IPv4 válida (ej. 239.168.20.2).";
            return false;
        }

        byte firstOctet = parsedIp.GetAddressBytes()[0];
        if (firstOctet < 224 || firstOctet > 239)
        {
            errorMessage = "La IP debe pertenecer al rango Multicast (224.0.0.0 a 239.255.255.255).";
            return false;
        }

        if (port < 1024 || port > 65535)
        {
            errorMessage = "El puerto UDP ITDL debe estar entre 1024 y 65535.";
            return false;
        }

        if (ttl < 1 || ttl > 255)
        {
            errorMessage = "El TTL debe estar entre 1 y 255 (recomendado 32 para radios Harris).";
            return false;
        }

        if (heartbeatMs < 250 || heartbeatMs > 60000)
        {
            errorMessage = "El intervalo de Heartbeat debe estar entre 250 ms y 60000 ms.";
            return false;
        }

        if (harrisNmeaPort < 1024 || harrisNmeaPort > 65535)
        {
            errorMessage = "El puerto UDP Harris NMEA debe estar entre 1024 y 65535.";
            return false;
        }

        if (harrisNmeaPort == port)
        {
            errorMessage = "El puerto Harris NMEA no puede coincidir con el puerto UDP ITDL.";
            return false;
        }

        Preferences.Default.Set(KeyMulticastIp, cleanIp);
        Preferences.Default.Set(KeyPort, port);
        Preferences.Default.Set(KeyTtl, ttl);
        Preferences.Default.Set(KeyHeartbeatMs, heartbeatMs);
        Preferences.Default.Set(KeyHarrisNmeaPort, harrisNmeaPort);

        CurrentOptions.MulticastAddress = cleanIp;
        CurrentOptions.Port = port;
        CurrentOptions.MulticastTtl = ttl;
        CurrentOptions.HeartbeatIntervalMs = heartbeatMs;
        CurrentOptions.HarrisNmeaPort = harrisNmeaPort;

        errorMessage = string.Empty;
        SettingsChanged?.Invoke();
        return true;
    }

    public void ResetToDefaults()
    {
        Preferences.Default.Remove(KeyMulticastIp);
        Preferences.Default.Remove(KeyPort);
        Preferences.Default.Remove(KeyTtl);
        Preferences.Default.Remove(KeyHeartbeatMs);
        Preferences.Default.Remove(KeyHarrisNmeaPort);

        LoadIntoOptions();
        SettingsChanged?.Invoke();
    }
}