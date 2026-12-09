using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SICOTAM.Protocol;
using SICOTAM.Services;

namespace SICOTAM.ViewModels;

public sealed partial class StartViewModel : ObservableObject
{
    private readonly IPlanComnsPickerService _pickerService;
    private readonly IPlanComnsLoader _planLoader;
    private readonly IPlanComnsRegistry _planRegistry;
    private readonly IAppNavigationService _navigationService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(EnterCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSettingsCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "Selecciona INGRESAR para cargar el Plan de Comunicaciones (.csv).";

    [ObservableProperty]
    private bool _hasError;

    public bool IsNotBusy => !IsBusy;

    public StartViewModel(
        IPlanComnsPickerService pickerService,
        IPlanComnsLoader planLoader,
        IPlanComnsRegistry planRegistry,
        IAppNavigationService navigationService)
    {
        _pickerService = pickerService ?? throw new ArgumentNullException(nameof(pickerService));
        _planLoader = planLoader ?? throw new ArgumentNullException(nameof(planLoader));
        _planRegistry = planRegistry ?? throw new ArgumentNullException(nameof(planRegistry));
        _navigationService = navigationService ?? throw new ArgumentNullException(nameof(navigationService));
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task EnterAsync()
    {
        IsBusy = true;
        HasError = false;
        StatusMessage = "Esperando selección del archivo CSV...";

        try
        {
            PickedPlanFile picked = await _pickerService.PickCsvInMemoryAsync();

            if (!picked.Success)
            {
                HasError = !picked.Cancelled;
                StatusMessage = picked.ErrorMessage;
                return;
            }

            StatusMessage = $"Procesando '{picked.FileName}' y derivando llaves (PBKDF2-HMAC-SHA256)...";

            await using var memoryStream = new MemoryStream(picked.ContentBytes, writable: false);
            PlanComnsLoadResult loadResult = await _planLoader.LoadFromCsvAsync(memoryStream);

            if (!loadResult.Success)
            {
                HasError = true;
                StatusMessage = $"Plan rechazado: {loadResult.ErrorMessage}";
                return;
            }

            bool committed = _planRegistry.LoadPlan(loadResult, picked.FileName);
            if (!committed)
            {
                HasError = true;
                StatusMessage = "No fue posible registrar los nodos del plan en memoria.";
                return;
            }

            StatusMessage = $"Plan listo | Folio: {loadResult.FolioSanitizado} | Nodos: {loadResult.Nodes.Count}";
            _navigationService.NavigateToMainPage();
        }
        catch (Exception ex)
        {
            HasError = true;
            StatusMessage = $"Error inesperado al cargar el plan: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private Task OpenSettingsAsync() => _navigationService.NavigateToSettingsPageAsync();
}