using SICOTAM.Protocol;

namespace SICOTAM.Services;

public interface INetworkSettingsService
{
    ItdlNetworkOptions CurrentOptions { get; }

    void LoadIntoOptions();
    bool TryValidateAndSave(string multicastIp, int port, int ttl, int heartbeatMs, out string errorMessage);
    void ResetToDefaults();
}