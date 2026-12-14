namespace SICOTAM.Services;

public interface IAppNavigationService
{
    void NavigateToMainPage();
    void NavigateToStartPage();
    Task NavigateToSettingsPageAsync();
    Task GoBackAsync();
    Task ShowMessageAsync(string title, string message, string cancel = "Aceptar");
    Task<bool> ShowConfirmationAsync(
        string title,
        string message,
        string accept = "Confirmar",
        string cancel = "Cancelar");
}