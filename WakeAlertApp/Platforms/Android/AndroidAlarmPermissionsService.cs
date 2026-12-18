using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using AndroidX.Core.Content;
using AndroidApp = Android.App.Application;
using AndroidUri = Android.Net.Uri;
using AndroidX.Core.App;

namespace WakeAlertApp.Services;

public sealed class AndroidAlarmPermissionsService : IAlarmPermissionsService
{
    public bool HasNotificationPermission()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return true;

        return ContextCompat.CheckSelfPermission(
            AndroidApp.Context,
            Manifest.Permission.PostNotifications) == Permission.Granted;
    }

    public async Task<bool> RequestNotificationPermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return true;

        var status = await Permissions.RequestAsync<PostNotificationsPermission>();
        return status == PermissionStatus.Granted;
    }

    public bool CanUseFullScreenIntent()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(34))
            return true;

        var nm = AndroidApp.Context.GetSystemService(Context.NotificationService) as NotificationManager;
        return nm?.CanUseFullScreenIntent() ?? false;
    }

    public void OpenFullScreenIntentSettings()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(34))
            return;

        var context = AndroidApp.Context;
        var intent = new Intent(Settings.ActionManageAppUseFullScreenIntent);
        intent.SetData(AndroidUri.Parse($"package:{context.PackageName}"));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
    }

    private sealed class PostNotificationsPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(Manifest.Permission.PostNotifications, true)];
    }

    public bool HasNotificationListenerAccess()
    {
        var context = AndroidApp.Context;
        var enabledPackages = NotificationManagerCompat.GetEnabledListenerPackages(context);
        return enabledPackages.Contains(context.PackageName ?? string.Empty);
    }

    public void OpenNotificationListenerSettings()
    {
        var context = AndroidApp.Context;
        var intent = new Intent(Settings.ActionNotificationListenerSettings);
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
    }
}