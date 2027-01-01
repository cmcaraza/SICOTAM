using SICOTAM.Protocol;

namespace SICOTAM.Services;

public interface INetworkSettingsService
{
    event Action? SettingsChanged;

    ItdlNetworkOptions CurrentOptions { get; }

    void LoadIntoOptions();

    bool TryValidateAndSave(
        string multicastIp,
        int port,
        int wanPort,
        int ttl,
        int heartbeatMs,
        int presenceTimeoutSeconds,
        int harrisNmeaPort,
        out string errorMessage);

    void ResetToDefaults();
}
