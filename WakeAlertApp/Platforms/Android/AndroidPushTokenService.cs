using Firebase.Messaging;
using GmsTask = Android.Gms.Tasks.Task;
using IGmsOnCompleteListener = Android.Gms.Tasks.IOnCompleteListener;

namespace WakeAlertApp.Services;

public sealed class AndroidPushTokenService(ICloudAlertClient cloudClient) : IPushTokenService
{
    private int _isSyncing;

    public async Task SyncTokenWithServerAsync()
    {
        if (Interlocked.Exchange(ref _isSyncing, 1) == 1)
            return;

        try
        {
            var token = await GetFcmTokenAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(token))
                return;

            AppSettings.FcmToken = token;
            System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Token ready: {token[..Math.Min(16, token.Length)]}...");

            var ok = await cloudClient.RegisterDeviceAsync().ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Server register ({AppSettings.DeviceId}): {ok}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] Sync error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isSyncing, 0);
        }
    }

    private static Task<string?> GetFcmTokenAsync()
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            FirebaseMessaging.Instance
                .GetToken()
                .AddOnCompleteListener(new TokenCompleteListener(tcs));
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }

        return tcs.Task;
    }

    private sealed class TokenCompleteListener(TaskCompletionSource<string?> tcs)
        : Java.Lang.Object, IGmsOnCompleteListener
    {
        public void OnComplete(GmsTask task)
        {
            if (task.IsSuccessful)
            {
                tcs.TrySetResult(task.Result?.ToString());
            }
            else
            {
                var err = task.Exception?.Message ?? "Failed to fetch FCM token";
                System.Diagnostics.Debug.WriteLine($"[WakeAlert FCM] GetToken failed: {err}");
                tcs.TrySetResult(null);
            }
        }
    }
}