namespace SICOTAM.Services;

public interface IMulticastLockService
{
    bool IsHeld { get; }
    void Acquire();
    void Release();
}