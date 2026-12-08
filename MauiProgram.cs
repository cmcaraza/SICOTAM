using SICOTAM.KeyDerivation;
using SICOTAM.Protocol;
using SICOTAM.Services;
using SICOTAM.ViewModels;

using Microsoft.Extensions.Logging;
using SkiaSharp.Views.Maui.Controls.Hosting;


namespace SICOTAM
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseSkiaSharp()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

            // Servicios (SOLID - Inversión de Dependencias)
            builder.Services.AddSingleton<IGpsService, MauiGpsService>();

            //ViewModels

            builder.Services.AddSingleton<MapViewModel>();
            builder.Services.AddSingleton<ChatViewModel>();
            builder.Services.AddSingleton<MainViewModel>();
            // Vistas
            builder.Services.AddSingleton<MainPage>();

            // Derivación de llaves (SOLID - Strategy / DIP)
            builder.Services.AddSingleton<IItdlKeyDerivationService, Pbkdf2KeyDerivationService>();

            // Protocolo ITDL (SOLID)
            builder.Services.AddSingleton<IItdlCryptoService, AesGcmCryptoService>();
            builder.Services.AddSingleton<IItdlFrameBuilder, ItdlFrameBuilder>();
            builder.Services.AddSingleton<IItdlFrameParser, ItdlFrameParser>();
            builder.Services.AddSingleton<IPlanComnsRegistry, InMemoryPlanComnsRegistry>();
            builder.Services.AddSingleton<IPlanComnsLoader, CsvPlanComnsLoader>();

            // Candado Multicast nativo por plataforma
            // Servicios nativos de red Wi-Fi / Multicast por plataforma
#if ANDROID
            builder.Services.AddSingleton<IMulticastLockService, SICOTAM.Platforms.Android.AndroidMulticastLockService>();
            builder.Services.AddSingleton<IWifiNetworkMonitorService, SICOTAM.Platforms.Android.AndroidWifiNetworkMonitorService>();
#else
            builder.Services.AddSingleton<IMulticastLockService, NoOpMulticastLockService>();
            builder.Services.AddSingleton<IWifiNetworkMonitorService, NoOpWifiNetworkMonitorService>();
#endif

            // Motor de Red y Controlador ITDL (UDP Multicast 239.168.20.2:5005 | HB 1s)
            builder.Services.AddSingleton(new ItdlNetworkOptions
            {
                MulticastAddress = "239.168.20.2",
                Port = 5005,
                MulticastTtl = 32,
                HeartbeatIntervalMs = 1000
            });
            builder.Services.AddSingleton<IItdlNetworkTransport, UdpMulticastTransport>();
            builder.Services.AddSingleton<IItdlController, ItdlDataLinkController>();





#if DEBUG
            builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
