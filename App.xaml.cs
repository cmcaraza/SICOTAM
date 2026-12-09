using SICOTAM.Views;

namespace SICOTAM
{
    public partial class App : Application
    {
        private readonly StartPage _startPage;

        public App(StartPage startPage)
        {
            InitializeComponent();
            _startPage = startPage;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new NavigationPage(_startPage));
        }
    }
}