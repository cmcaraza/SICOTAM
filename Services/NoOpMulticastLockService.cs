namespace SICOTAM.Services;

public sealed class NoOpMulticastLockService : IMulticastLockService
{
    public bool IsHeld => false;
    public void Acquire() { }
    public void Release() { }
}