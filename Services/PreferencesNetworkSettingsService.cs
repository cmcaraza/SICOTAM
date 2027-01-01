using System.Net;
using System.Net.Sockets;
using Microsoft.Maui.Storage;
using SICOTAM.Protocol;

namespace SICOTAM.Services;

public sealed class PreferencesNetworkSettingsService : INetworkSettingsService
{
    public const string DefaultMulticastIp = ItdlConstants.DefaultMulticastAddress;
    public const int DefaultPort = ItdlConstants.DefaultRfPort;
    public const int DefaultWanPort = ItdlConstants.DefaultWanPort;
    public const int DefaultTtl = ItdlConstants.DefaultMulticastTtl;
    public const int DefaultHeartbeatMs = ItdlConstants.DefaultHeartbeatIntervalMs;
    public const int DefaultPresenceTimeoutSeconds = ItdlConstants.DefaultPresenceTimeoutSeconds;
    public const int DefaultHarrisNmeaPort = ItdlConstants.DefaultHarrisNmeaPort;

    private const string KeyMulticastIp = "itdl_multicast_ip";
    private const string KeyPort = "itdl_port";
    private const string KeyWanPort = "itdl_wan_port";
    private const string KeyTtl = "itdl_ttl";
    private const string KeyHeartbeatMs = "itdl_heartbeat_ms";
    private const string KeyPresenceTimeoutSec = "itdl_presence_timeout_sec";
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
        CurrentOptions.WanPort = Preferences.Default.Get(KeyWanPort, DefaultWanPort);
        CurrentOptions.MulticastTtl = Preferences.Default.Get(KeyTtl, DefaultTtl);
        CurrentOptions.HeartbeatIntervalMs = Preferences.Default.Get(KeyHeartbeatMs, DefaultHeartbeatMs);
        CurrentOptions.HarrisNmeaPort = Preferences.Default.Get(KeyHarrisNmeaPort, DefaultHarrisNmeaPort);

        int savedTimeout = Preferences.Default.Get(KeyPresenceTimeoutSec, DefaultPresenceTimeoutSeconds);
        int minTimeout = ComputeMinimumPresenceTimeoutSeconds(CurrentOptions.HeartbeatIntervalMs);
        CurrentOptions.PresenceTimeoutSeconds = Math.Clamp(
            savedTimeout,
            minTimeout,
            ItdlConstants.MaxPresenceTimeoutSeconds);
    }

    public bool TryValidateAndSave(
        string multicastIp,
        int port,
        int wanPort,
        int ttl,
        int heartbeatMs,
        int presenceTimeoutSeconds,
        int harrisNmeaPort,
        out string errorMessage)
    {
        string cleanIp = (multicastIp ?? string.Empty).Trim();

        if (!IPAddress.TryParse(cleanIp, out IPAddress? parsedIp) ||
            parsedIp.AddressFamily != AddressFamily.InterNetwork)
        {
            errorMessage = $"La dirección Multicast debe ser una IPv4 válida (ej. {DefaultMulticastIp}).";
            return false;
        }

        byte firstOctet = parsedIp.GetAddressBytes()[0];
        if (firstOctet < 224 || firstOctet > 239)
        {
            errorMessage = "La IP debe pertenecer al rango Multicast (224.0.0.0 a 239.255.255.255).";
            return false;
        }

        if (port < ItdlConstants.MinUdpPort || port > ItdlConstants.MaxUdpPort)
        {
            errorMessage = $"El puerto UDP ITDL RF debe estar entre {ItdlConstants.MinUdpPort} y {ItdlConstants.MaxUdpPort}.";
            return false;
        }

        if (wanPort < ItdlConstants.MinUdpPort || wanPort > ItdlConstants.MaxUdpPort)
        {
            errorMessage = $"El puerto UDP ITDL WAN debe estar entre {ItdlConstants.MinUdpPort} y {ItdlConstants.MaxUdpPort}.";
            return false;
        }

        if (wanPort == port)
        {
            errorMessage = "El puerto UDP WAN no puede coincidir con el puerto UDP RF.";
            return false;
        }

        if (ttl < ItdlConstants.MinMulticastTtl || ttl > ItdlConstants.MaxMulticastTtl)
        {
            errorMessage = $"El TTL debe estar entre {ItdlConstants.MinMulticastTtl} y {ItdlConstants.MaxMulticastTtl} (recomendado {DefaultTtl} para radios Harris).";
            return false;
        }

        if (heartbeatMs < ItdlConstants.MinHeartbeatIntervalMs || heartbeatMs > ItdlConstants.MaxHeartbeatIntervalMs)
        {
            errorMessage = $"El intervalo de Heartbeat debe estar entre {ItdlConstants.MinHeartbeatIntervalMs} ms y {ItdlConstants.MaxHeartbeatIntervalMs} ms.";
            return false;
        }

        if (presenceTimeoutSeconds < ItdlConstants.MinPresenceTimeoutSeconds ||
            presenceTimeoutSeconds > ItdlConstants.MaxPresenceTimeoutSeconds)
        {
            errorMessage = $"El timeout de presencia debe estar entre {ItdlConstants.MinPresenceTimeoutSeconds} s y {ItdlConstants.MaxPresenceTimeoutSeconds} s.";
            return false;
        }

        int minRequiredTimeout = ComputeMinimumPresenceTimeoutSeconds(heartbeatMs);
        if (presenceTimeoutSeconds < minRequiredTimeout)
        {
            errorMessage = $"El timeout de presencia debe ser al menos {minRequiredTimeout} s (>= {ItdlConstants.MinPresenceTimeoutHeartbeatMultiplier} × Heartbeat de {heartbeatMs} ms).";
            return false;
        }

        if (harrisNmeaPort < ItdlConstants.MinUdpPort || harrisNmeaPort > ItdlConstants.MaxUdpPort)
        {
            errorMessage = $"El puerto UDP Harris NMEA debe estar entre {ItdlConstants.MinUdpPort} y {ItdlConstants.MaxUdpPort}.";
            return false;
        }

        if (harrisNmeaPort == port || harrisNmeaPort == wanPort)
        {
            errorMessage = "El puerto Harris NMEA no puede coincidir con los puertos UDP ITDL (RF o WAN).";
            return false;
        }

        Preferences.Default.Set(KeyMulticastIp, cleanIp);
        Preferences.Default.Set(KeyPort, port);
        Preferences.Default.Set(KeyWanPort, wanPort);
        Preferences.Default.Set(KeyTtl, ttl);
        Preferences.Default.Set(KeyHeartbeatMs, heartbeatMs);
        Preferences.Default.Set(KeyPresenceTimeoutSec, presenceTimeoutSeconds);
        Preferences.Default.Set(KeyHarrisNmeaPort, harrisNmeaPort);

        CurrentOptions.MulticastAddress = cleanIp;
        CurrentOptions.Port = port;
        CurrentOptions.WanPort = wanPort;
        CurrentOptions.MulticastTtl = ttl;
        CurrentOptions.HeartbeatIntervalMs = heartbeatMs;
        CurrentOptions.PresenceTimeoutSeconds = presenceTimeoutSeconds;
        CurrentOptions.HarrisNmeaPort = harrisNmeaPort;

        errorMessage = string.Empty;
        SettingsChanged?.Invoke();
        return true;
    }

    public void ResetToDefaults()
    {
        Preferences.Default.Remove(KeyMulticastIp);
        Preferences.Default.Remove(KeyPort);
        Preferences.Default.Remove(KeyWanPort);
        Preferences.Default.Remove(KeyTtl);
        Preferences.Default.Remove(KeyHeartbeatMs);
        Preferences.Default.Remove(KeyPresenceTimeoutSec);
        Preferences.Default.Remove(KeyHarrisNmeaPort);

        LoadIntoOptions();
        SettingsChanged?.Invoke();
    }

    private static int ComputeMinimumPresenceTimeoutSeconds(int heartbeatMs)
    {
        int safeHbMs = Math.Clamp(
            heartbeatMs,
            ItdlConstants.MinHeartbeatIntervalMs,
            ItdlConstants.MaxHeartbeatIntervalMs);

        int byHeartbeat = (int)Math.Ceiling(
            (safeHbMs * (double)ItdlConstants.MinPresenceTimeoutHeartbeatMultiplier) / 1000.0);

        return Math.Max(ItdlConstants.MinPresenceTimeoutSeconds, byHeartbeat);
    }
}