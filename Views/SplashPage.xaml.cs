using SICOTAM.Services;

namespace SICOTAM.Views;

public partial class SplashPage : ContentPage
{
    private readonly IAppNavigationService _navigationService;
    private CancellationTokenSource? _animationCts;
    private int _hasNavigated;
    private bool _animationStarted;

    public SplashPage(IAppNavigationService navigationService)
    {
        InitializeComponent();
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        if (_animationStarted)
            return;

        _animationStarted = true;
        _animationCts = new CancellationTokenSource();
        _ = RunAnimationAsync(_animationCts.Token);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        CancelAnimation();
    }

    private async Task RunAnimationAsync(CancellationToken ct)
    {
        try
        {
            // 1. Entrada suave del mapa de México a pantalla completa (~5 s de recorrido total)
            Task mapFade = MapBackgroundImage.FadeTo(1.0, 1200, Easing.CubicOut);
            Task mapZoom = MapBackgroundImage.ScaleTo(1.10, 4800, Easing.SinInOut);

            await Task.Delay(350, ct);

            // 2. Estilo A: "SICOTAM" se acerca/asienta en el centro
            await Task.WhenAll(
                TitleLabel.FadeTo(1.0, 1000, Easing.CubicOut),
                TitleLabel.ScaleTo(1.0, 1250, Easing.CubicOut));

            if (ct.IsCancellationRequested)
                return;

            // 3. Línea táctica verde se despliega
            AccentLine.Opacity = 0.9;
            await AccentLine.ScaleXTo(1.0, 600, Easing.CubicOut);

            if (ct.IsCancellationRequested)
                return;

            // 4. Subtítulo e indicación aparecen suavemente
            await Task.WhenAll(
                SubtitleLabel.FadeTo(1.0, 750, Easing.CubicOut),
                SubtitleLabel.TranslateTo(0, 0, 750, Easing.CubicOut),
                SkipHintLabel.FadeTo(0.75, 600, Easing.Linear));

            // 5. Espera para apreciar toda la escena (~5 s acumulados)
            await Task.Delay(2100, ct);

            await mapFade;
            _ = mapZoom;

            // 6. Transición suave hacia StartPage
            await this.FadeTo(0.0, 350, Easing.CubicIn);
            NavigateToStartOnce();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SplashPage] Error en animación: {ex.Message}");
            NavigateToStartOnce();
        }
    }

    private void OnSplashTapped(object? sender, TappedEventArgs e)
    {
        CancelAnimation();
        NavigateToStartOnce();
    }

    private void CancelAnimation()
    {
        try { _animationCts?.Cancel(); } catch { }
        try { _animationCts?.Dispose(); } catch { }
        _animationCts = null;
    }

    private void NavigateToStartOnce()
    {
        if (Interlocked.Exchange(ref _hasNavigated, 1) == 1)
            return;

        _navigationService.NavigateToStartPage();
    }
}