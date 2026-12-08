using SICOTAM.Models;

namespace SICOTAM.Services
{
    public interface IGpsService
    {
        event EventHandler<GpsPosition>? PositionUpdated;
        GpsPosition? LastKnownPosition { get; }
        Task<bool> StartAsync();
        void Stop();


    }
}
