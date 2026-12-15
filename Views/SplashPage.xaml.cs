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

#if ANDROID
        if (Platform.CurrentActivity is global::Android.App.Activity activity)
        {
            activity.RequestedOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape;
        }
#endif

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
            Task mapFade = MapBackgroundImage.FadeTo(1.0, 1200, Easing.CubicOut);
            Task mapZoom = MapBackgroundImage.ScaleTo(1.10, 4800, Easing.SinInOut);

            await Task.Delay(350, ct);

            await Task.WhenAll(
                TitleLabel.FadeTo(1.0, 1000, Easing.CubicOut),
                TitleLabel.ScaleTo(1.0, 1250, Easing.CubicOut));

            if (ct.IsCancellationRequested)
                return;

            AccentLine.Opacity = 0.9;
            await AccentLine.ScaleXTo(1.0, 600, Easing.CubicOut);

            if (ct.IsCancellationRequested)
                return;

            await Task.WhenAll(
                SubtitleLabel.FadeTo(1.0, 750, Easing.CubicOut),
                SubtitleLabel.TranslateTo(0, 0, 750, Easing.CubicOut),
                SkipHintLabel.FadeTo(0.75, 600, Easing.Linear));

            await Task.Delay(2100, ct);

            await mapFade;
            _ = mapZoom;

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

#if ANDROID
        if (Platform.CurrentActivity is global::Android.App.Activity activity)
        {
            activity.RequestedOrientation = global::Android.Content.PM.ScreenOrientation.FullUser;
        }
#endif

        _navigationService.NavigateToStartPage();
    }
}