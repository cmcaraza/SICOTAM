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

    public void NavigateToStartPage()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Window? window = Application.Current?.Windows.FirstOrDefault();
            if (window is null)
                return;

            var startPage = _serviceProvider.GetRequiredService<StartPage>();
            window.Page = new NavigationPage(startPage);
        });
    }

    public async Task NavigateToSettingsPageAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            Window? window = Application.Current?.Windows.FirstOrDefault();
            if (window?.Page is NavigationPage navPage)
            {
                if (navPage.CurrentPage is SettingsPage)
                    return;

                var settingsPage = _serviceProvider.GetRequiredService<SettingsPage>();
                await navPage.PushAsync(settingsPage);
                return;
            }

            if (window?.Page is Page currentPage)
            {
                if (currentPage.Navigation.ModalStack.LastOrDefault() is SettingsPage)
                    return;

                var settingsPage = _serviceProvider.GetRequiredService<SettingsPage>();
                await currentPage.Navigation.PushModalAsync(settingsPage, animated: true);
            }
        });
    }

    public async Task GoBackAsync()
    {
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            Window? window = Application.Current?.Windows.FirstOrDefault();
            if (window?.Page is Page currentPage && currentPage.Navigation.ModalStack.Count > 0)
            {
                await currentPage.Navigation.PopModalAsync(animated: true);
                return;
            }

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

    public async Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        string accept = "Confirmar",
        string cancel = "Cancelar")
    {
        Page? currentPage = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (currentPage is null)
            return false;

        return await MainThread.InvokeOnMainThreadAsync(() =>
            currentPage.DisplayAlert(title, message, accept, cancel));
    }

    public async Task<string?> ShowActionSheetAsync(string title, string cancel, params string[] buttons)
    {
        Page? currentPage = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (currentPage is null)
            return null;

        return await MainThread.InvokeOnMainThreadAsync(() =>
            currentPage.DisplayActionSheet(title, cancel, destruction: null, buttons));
    }






}