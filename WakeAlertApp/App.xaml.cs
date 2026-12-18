using WakeAlertApp.Pages;
using WakeAlertApp.Services;

namespace WakeAlertApp;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        if (AppSettings.HasAcceptedTerms)
            return new Window(new AppShell());

        Window? window = null;
        var agreementPage = new UserAgreementPage(
            isReadOnly: false,
            onAccepted: () =>
            {
                if (window is not null)
                    window.Page = new AppShell();
            });

        window = new Window(agreementPage);
        return window;
    }
}