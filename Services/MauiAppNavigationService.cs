using SICOTAM.Views;


namespace SICOTAM.Services;

public sealed class MauiAppNavigationService : IAppNavigationService
{
    private readonly IServiceProvider _serviceProvider;

    public MauiAppNavigationService(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    public void NavigateToMainPage()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Window? window = Application.Current?.Windows.FirstOrDefault();
            if (window is null)
                return;

            var mainPage = _serviceProvider.GetRequiredService<MainPage>();
            window.Page = mainPage;
        });
    }

    public async Task NavigateToSettingsPageAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            Window? window = Application.Current?.Windows.FirstOrDefault();
            if (window?.Page is NavigationPage navPage)
            {
                var settingsPage = _serviceProvider.GetRequiredService<SettingsPage>();
                await navPage.PushAsync(settingsPage);
            }
        });
    }

    public async Task GoBackAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            Window? window = Application.Current?.Windows.FirstOrDefault();
            if (window?.Page is NavigationPage navPage && navPage.Navigation.NavigationStack.Count > 1)
            {
                await navPage.PopAsync();
            }
        });
    }

    public async Task ShowMessageAsync(string title, string message, string cancel = "Aceptar")
    {
        Page? currentPage = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (currentPage is null)
            return;

        await MainThread.InvokeOnMainThreadAsync(() =>
            currentPage.DisplayAlert(title, message, cancel));
    }
}