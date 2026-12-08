using Android.Content;
using Android.Net.Wifi;
using SICOTAM.Services;

namespace SICOTAM.Platforms.Android;

public sealed class AndroidMulticastLockService : IMulticastLockService
{
    private readonly object _sync = new();
    private WifiManager.MulticastLock? _multicastLock;

    public bool IsHeld
    {
        get
        {
            lock (_sync)
            {
                return _multicastLock?.IsHeld == true;
            }
        }
    }

    public void Acquire()
    {
        lock (_sync)
        {
            if (_multicastLock?.IsHeld == true)
                return;

            var context = global::Android.App.Application.Context;
            if (context.GetSystemService(Context.WifiService) is not WifiManager wifiManager)
            {
                System.Diagnostics.Debug.WriteLine("[AndroidMulticastLock] No se pudo obtener WifiManager.");
                return;
            }

            _multicastLock ??= wifiManager.CreateMulticastLock("SICOTAM_ITDL_MULTICAST");
            if (_multicastLock is null)
                return;

            _multicastLock.SetReferenceCounted(false);
            _multicastLock.Acquire();
            System.Diagnostics.Debug.WriteLine("[AndroidMulticastLock] MulticastLock adquirido correctamente.");
        }
    }

    public void Release()
    {
        lock (_sync)
        {
            if (_multicastLock is { IsHeld: true })
            {
                _multicastLock.Release();
                System.Diagnostics.Debug.WriteLine("[AndroidMulticastLock] MulticastLock liberado.");
            }
        }
    }
}