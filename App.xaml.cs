using SICOTAM.Views;

namespace SICOTAM
{
    public partial class App : Application
    {
        private readonly SplashPage _splashPage;

        public App(SplashPage splashPage)
        {
            InitializeComponent();
            _splashPage = splashPage;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(_splashPage);
        }
    }
}