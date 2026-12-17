using SICOTAM.Views;

namespace SICOTAM;

public partial class App : Application
{
    private readonly IServiceProvider _serviceProvider;

    public App(IServiceProvider serviceProvider)
    {
        InitializeComponent();
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var splashPage = _serviceProvider.GetRequiredService<SplashPage>();
        return new Window(splashPage);
    }
}