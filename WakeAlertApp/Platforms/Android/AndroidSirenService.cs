using Android.Content;
using AndroidX.Core.Content;
using WakeAlertApp.Models;
using AndroidApp = Android.App.Application;

namespace WakeAlertApp.Services;

public sealed class AndroidSirenService : ISirenService
{
    public AndroidSirenService()
    {
        SirenForegroundService.RunningStateChanged += OnServiceStateChanged;
    }

    public bool IsPlaying => SirenForegroundService.IsRunning;

    public AlarmPayload? CurrentPayload => SirenForegroundService.ActivePayload;

    public event EventHandler<bool>? StateChanged;

    public Task StartAsync(AlarmPayload payload)
    {
        SirenForegroundService.StartSiren(AndroidApp.Context, payload);
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        if (!SirenForegroundService.IsRunning)
            return Task.CompletedTask;

        var context = AndroidApp.Context;
        var intent = new Intent(context, typeof(SirenForegroundService));
        intent.SetAction(SirenForegroundService.ActionStop);
        context.StartService(intent);

        return Task.CompletedTask;
    }

    private void OnServiceStateChanged(object? sender, bool isPlaying)
    {
        StateChanged?.Invoke(this, isPlaying);
    }
}