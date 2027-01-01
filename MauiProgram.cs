using SICOTAM.KeyDerivation;
using SICOTAM.Protocol;
using SICOTAM.Services;
using SICOTAM.ViewModels;
using SICOTAM.Views;
using SICOTAM.Persistence;
using SICOTAM.Persistence.Catalogs;
using SICOTAM.Protocol.Nmea;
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
            builder.Services.AddSingleton<IPlanComnsPickerService, MauiPlanComnsPickerService>();
            builder.Services.AddSingleton<IAppNavigationService, MauiAppNavigationService>();
            builder.Services.AddSingleton<ITacticalLogService, InMemoryTacticalLogService>();
            builder.Services.AddSingleton<IMissionDatabaseService, SqlCipherMissionDatabaseService>();
            builder.Services.AddSingleton<ITacticalCatalogService, SqliteTacticalCatalogService>();
            builder.Services.AddSingleton<IOfflineMapStorageService, OfflineMapStorageService>();
            builder.Services.AddSingleton<IOfflineVectorStorageService, OfflineVectorStorageService>();
            builder.Services.AddSingleton<IOwnPositionBftService, OwnPositionBftService>();

            // ViewModels
            builder.Services.AddTransient<StartViewModel>();
            builder.Services.AddTransient<SettingsViewModel>();
            builder.Services.AddSingleton<MapViewModel>();
            builder.Services.AddSingleton<ChatViewModel>();
            builder.Services.AddSingleton<LogViewModel>();
            builder.Services.AddSingleton<MainViewModel>();
            builder.Services.AddSingleton<CopViewModel>();
            builder.Services.AddSingleton<DrawingViewModel>();
            builder.Services.AddSingleton<OfflineMapsViewModel>();


            // Vistas
            builder.Services.AddTransient<SplashPage>();
            builder.Services.AddTransient<StartPage>();
            builder.Services.AddTransient<SettingsPage>();
            builder.Services.AddTransient<MainPage>();

            // Derivación de llaves (SOLID - Strategy / DIP)
            builder.Services.AddSingleton<IItdlKeyDerivationService, Pbkdf2KeyDerivationService>();

            // Protocolo ITDL (SOLID)
            builder.Services.AddSingleton<IItdlCryptoService, AesGcmCryptoService>();
            builder.Services.AddSingleton<IItdlFrameBuilder, ItdlFrameBuilder>();
            builder.Services.AddSingleton<IItdlFrameParser, ItdlFrameParser>();
            builder.Services.AddSingleton<IPlanComnsRegistry, InMemoryPlanComnsRegistry>();
            builder.Services.AddSingleton<IPlanComnsLoader, CsvPlanComnsLoader>();

            // Servicios nativos de red Wi-Fi / Multicast por plataforma
#if ANDROID
            builder.Services.AddSingleton<IGpsService, SICOTAM.Platforms.Android.AndroidGpsService>();
            builder.Services.AddSingleton<IMulticastLockService, SICOTAM.Platforms.Android.AndroidMulticastLockService>();
            builder.Services.AddSingleton<IWifiNetworkMonitorService, SICOTAM.Platforms.Android.AndroidWifiNetworkMonitorService>();
            builder.Services.AddSingleton<IWanNetworkMonitorService, SICOTAM.Platforms.Android.AndroidWanNetworkMonitorService>();
            builder.Services.AddSingleton<IItdlBackgroundService, SICOTAM.Platforms.Android.AndroidItdlBackgroundService>();
#else
            builder.Services.AddSingleton<IGpsService, MauiGpsService>();
            builder.Services.AddSingleton<IMulticastLockService, NoOpMulticastLockService>();
            builder.Services.AddSingleton<IWifiNetworkMonitorService, NoOpWifiNetworkMonitorService>();
            builder.Services.AddSingleton<IWanNetworkMonitorService, NoOpWanNetworkMonitorService>();
            builder.Services.AddSingleton<IItdlBackgroundService, NoOpItdlBackgroundService>();
#endif

            // Persistencia de configuración de red ITDL (Preferences / SharedPreferences)
            var networkOptions = new ItdlNetworkOptions();
            var networkSettingsService = new PreferencesNetworkSettingsService(networkOptions);
            builder.Services.AddSingleton(networkOptions);
            builder.Services.AddSingleton<INetworkSettingsService>(networkSettingsService);

            // Motor de Red y Controlador ITDL (RF :5005 + WAN :5006)
            builder.Services.AddSingleton<IItdlNetworkTransport, UdpMulticastTransport>();
            builder.Services.AddSingleton<IItdlWanTransport, UdpWanUnicastTransport>();
            builder.Services.AddSingleton<IItdlController, ItdlDataLinkController>();
            // Receptor NMEA de radios Harris Falcon III (UDP 10011)
            builder.Services.AddSingleton<IHarrisNmeaListener, HarrisNmeaListener>();


#if DEBUG
            builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}