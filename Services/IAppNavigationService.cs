namespace SICOTAM.Services;

public interface IAppNavigationService
{
    void NavigateToMainPage();
    Task NavigateToSettingsPageAsync();
    Task GoBackAsync();
    Task ShowMessageAsync(string title, string message, string cancel = "Aceptar");
}