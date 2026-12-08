namespace SICOTAM.Services;

public sealed record PickedPlanFile(
    bool Success,
    bool Cancelled,
    string FileName,
    byte[] ContentBytes,
    string ErrorMessage);

public interface IPlanComnsPickerService
{
    Task<PickedPlanFile> PickCsvInMemoryAsync(CancellationToken cancellationToken = default);
}