using Microsoft.Extensions.Logging;
using WakeAlertApp.Services;

namespace WakeAlertApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

#if ANDROID
        builder.Services.AddSingleton<ISirenService, AndroidSirenService>();
        builder.Services.AddSingleton<IAlarmPermissionsService, AndroidAlarmPermissionsService>();
        builder.Services.AddSingleton<IRuleRepository, SqliteRuleRepository>();
        builder.Services.AddSingleton<IInstalledAppsService, AndroidInstalledAppsService>();
        builder.Services.AddSingleton<ICloudAlertClient, CloudAlertClient>();
        builder.Services.AddSingleton<IPushTokenService, AndroidPushTokenService>();
        builder.Services.AddSingleton<IBillingClient, BillingClient>();

#endif

        builder.Services.AddTransient<MainPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}