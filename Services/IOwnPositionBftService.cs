using SICOTAM.Models;

namespace SICOTAM.Services;

public sealed record BftToggleResult(bool Success, bool IsEnabled, string Message);

public interface IOwnPositionBftService : IDisposable
{
    event Action? StateChanged;

    bool IsBftEnabled { get; }
    bool IsExternalGpsSource { get; }
    bool CanUseBft { get; }
    bool IsSignalLost { get; }
    OwnPositionVisualState CurrentVisualState { get; }
    string StatusSummary { get; }
    string? AlertBannerText { get; }

    void StartSession();
    void StopSession();
    void ResetForPlanRotation();
    void SetGpsSource(bool isExternalHarris);
    void OnPositionFixReceived(GpsPosition position, bool isExternalHarris);
    BftToggleResult TrySetBftEnabled(bool enable);
    BftToggleResult ToggleBft();
}