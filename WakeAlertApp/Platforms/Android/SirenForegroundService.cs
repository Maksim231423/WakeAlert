using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using AndroidX.Core.App;
using WakeAlertApp.Models;
using AndroidStream = Android.Media.Stream;

namespace WakeAlertApp.Services;

[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class SirenForegroundService : Service
{
    public const string ActionStart = "WakeAlertApp.action.START_SIREN";
    public const string ActionStop = "WakeAlertApp.action.STOP_SIREN";

    public const string ExtraTitle = "extra_title";
    public const string ExtraMessage = "extra_message";
    public const string ExtraSource = "extra_source";
    public const string ExtraSoundId = "extra_sound_id";
    public const string ExtraPackageName = "extra_package_name";

    private const string ChannelId = "wakealert_siren_channel_v1";
    private const int NotificationId = 1001;

    private readonly object _syncLock = new();
    private MediaPlayer? _mediaPlayer;
    private AudioManager? _audioManager;
    private Vibrator? _vibrator;
    private PowerManager.WakeLock? _wakeLock;
    private int? _previousAlarmVolume;
    private CancellationTokenSource? _callMonitorCts;

    public static bool IsRunning { get; private set; }
    public static AlarmPayload? ActivePayload { get; private set; }
    public static event EventHandler<bool>? RunningStateChanged;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            StopSirenAndSelf();
            return StartCommandResult.NotSticky;
        }

        var payload = ParsePayload(intent);

        EnsureNotificationChannel();
        var notification = BuildAlarmNotification(payload);

        // Вызываем StartForeground сразу (требование Android 14/15)
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeMediaPlayback);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }

        StartSirenEngine(payload);
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        StopSirenEngine();
        base.OnDestroy();
    }

    public static void StartSiren(Context context, AlarmPayload payload)
    {
        if (payload.Source != AlarmSource.Test)
        {
            AppVersionGuard.TriggerBackgroundPingIfDue();
            if (!AppVersionGuard.IsBackgroundAlertAllowed())
                return;
        }

        var intent = new Intent(context, typeof(SirenForegroundService));
        intent.SetAction(ActionStart);
        intent.PutExtra(ExtraTitle, payload.Title);
        intent.PutExtra(ExtraMessage, payload.Message);
        intent.PutExtra(ExtraSource, payload.Source.ToString());
        intent.PutExtra(ExtraSoundId, payload.SoundId);
        intent.PutExtra(ExtraPackageName, payload.PackageName);

        AndroidX.Core.Content.ContextCompat.StartForegroundService(context, intent);
    }

    public static void StopSiren(Context context)
    {
        if (!IsRunning)
            return;

        var intent = new Intent(context, typeof(SirenForegroundService));
        intent.SetAction(ActionStop);
        context.StartService(intent);
    }

    private static AlarmPayload ParsePayload(Intent? intent)
    {
        var sourceRaw = intent?.GetStringExtra(ExtraSource);
        var source = Enum.TryParse<AlarmSource>(sourceRaw, out var parsed)
            ? parsed
            : AlarmSource.Test;

        var rawTitle = intent?.GetStringExtra(ExtraTitle);

        return new AlarmPayload
        {
            Title = string.IsNullOrWhiteSpace(rawTitle) ? LocalizationManager.Instance["AppTitle"] : rawTitle,
            Message = intent?.GetStringExtra(ExtraMessage) ?? string.Empty,
            Source = source,
            PackageName = intent?.GetStringExtra(ExtraPackageName),
            SoundId = intent?.GetStringExtra(ExtraSoundId)
        };
    }

    private void EnsureNotificationChannel()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return;

        var nm = GetSystemService(NotificationService) as NotificationManager;
        if (nm is null || nm.GetNotificationChannel(ChannelId) is not null)
            return;

        var channel = new NotificationChannel(
            ChannelId,
            LocalizationManager.Instance["NotifChannelName"],
            NotificationImportance.High)
        {
            Description = LocalizationManager.Instance["NotifChannelDesc"],
            LockscreenVisibility = NotificationVisibility.Public
        };

        // Звуком и вибрацией управляем сами через канал будильника
        channel.SetSound(null, null);
        channel.EnableVibration(false);
        channel.SetBypassDnd(true);

        nm.CreateNotificationChannel(channel);
    }

    private Notification BuildAlarmNotification(AlarmPayload payload)
    {
        var fullScreenIntent = new Intent(this, typeof(AlarmActivity));
        fullScreenIntent.PutExtra(ExtraTitle, payload.Title);
        fullScreenIntent.PutExtra(ExtraMessage, payload.Message);
        fullScreenIntent.PutExtra(ExtraPackageName, payload.PackageName);
        fullScreenIntent.AddFlags(
            ActivityFlags.NewTask |
            ActivityFlags.ClearTop |
            ActivityFlags.SingleTop);

        var fullScreenPendingIntent = PendingIntent.GetActivity(
            this,
            1,
            fullScreenIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var stopIntent = new Intent(this, typeof(SirenForegroundService));
        stopIntent.SetAction(ActionStop);

        var stopPendingIntent = PendingIntent.GetService(
            this,
            2,
            stopIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var text = string.IsNullOrWhiteSpace(payload.Message)
            ? LocalizationManager.Instance["NotifTapToStop"]
            : payload.Message;

        var isIncomingCall = payload.Source == AlarmSource.IncomingCall;

        var builder = new NotificationCompat.Builder(this, ChannelId)
            .SetSmallIcon(Android.Resource.Drawable.IcLockIdleAlarm)
            .SetContentTitle(payload.Title)
            .SetContentText(text)
            .SetPriority(isIncomingCall ? NotificationCompat.PriorityHigh : NotificationCompat.PriorityMax)
            .SetCategory(NotificationCompat.CategoryAlarm)
            .SetVisibility(NotificationCompat.VisibilityPublic)
            .SetOngoing(true)
            .SetAutoCancel(false)
            .SetContentIntent(isIncomingCall ? stopPendingIntent : fullScreenPendingIntent)
            .AddAction(
                Android.Resource.Drawable.IcMenuCloseClearCancel,
                LocalizationManager.Instance["StopSirenButton"],
                stopPendingIntent);

        // Для звонков НЕ открываем полноэкранный AlarmActivity, чтобы не закрывать кнопки ответа/сброса
        if (!isIncomingCall)
        {
            builder.SetFullScreenIntent(fullScreenPendingIntent, true);
        }

        return builder.Build()!;
    }

    private void StartSirenEngine(AlarmPayload payload)
    {
        lock (_syncLock)
        {
            ActivePayload = payload;
            if (IsRunning)
                return;

            _audioManager ??= GetSystemService(AudioService) as AudioManager;
            AcquireWakeLock();

            if (_audioManager is not null)
            {
                _previousAlarmVolume = _audioManager.GetStreamVolume(AndroidStream.Alarm);
                int maxVolume = _audioManager.GetStreamMaxVolume(AndroidStream.Alarm);

                int volumePercent = AppSettings.AlarmVolumePercent;
                int targetVolume = Math.Clamp(
                    (int)Math.Ceiling(maxVolume * (volumePercent / 100.0)),
                    1,
                    maxVolume);

                try
                {
                    _audioManager.SetStreamVolume(
                        AndroidStream.Alarm,
                        targetVolume,
                        (VolumeNotificationFlags)0);
                }
                catch (Java.Lang.SecurityException)
                {
                    // Страховка на случай «Полной тишины» без права DND
                }
            }

            var alarmUri = RingtoneManager.GetDefaultUri(RingtoneType.Alarm)
                           ?? RingtoneManager.GetDefaultUri(RingtoneType.Ringtone)
                           ?? RingtoneManager.GetDefaultUri(RingtoneType.Notification);

            if (alarmUri is not null)
            {
                var audioAttributes = new AudioAttributes.Builder()
                    .SetUsage(AudioUsageKind.Alarm)!
                    .SetContentType(AudioContentType.Sonification)!
                    .Build()!;

                var player = new MediaPlayer();
                player.SetAudioAttributes(audioAttributes);
                player.SetDataSource(this, alarmUri);
                player.Looping = true;
                player.SetVolume(1.0f, 1.0f);
                player.Prepare();
                player.Start();
                _mediaPlayer = player;
            }

            StartVibration();
            IsRunning = true;

            if (payload.Source == AlarmSource.IncomingCall)
            {
                StartCallAnswerMonitor();
            }
        }

        RunningStateChanged?.Invoke(null, true);
    }

    private void StopSirenAndSelf()
    {
        StopSirenEngine();

        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            StopForeground(StopForegroundFlags.Remove);
        }
        else
        {
#pragma warning disable CA1422
            StopForeground(true);
#pragma warning restore CA1422
        }

        StopSelf();
    }

    private void StopSirenEngine()
    {
        bool wasRunning;

        lock (_syncLock)
        {
            wasRunning = IsRunning;
            _callMonitorCts?.Cancel();
            _callMonitorCts?.Dispose();
            _callMonitorCts = null;

            if (_mediaPlayer is not null)
            {
                try
                {
                    if (_mediaPlayer.IsPlaying)
                        _mediaPlayer.Stop();
                }
                catch (Java.Lang.IllegalStateException)
                {
                }
                finally
                {
                    _mediaPlayer.Reset();
                    _mediaPlayer.Release();
                    _mediaPlayer.Dispose();
                    _mediaPlayer = null;
                }
            }

            StopVibration();
            RestoreVolume();
            ReleaseWakeLock();

            ActivePayload = null;
            IsRunning = false;
        }

        if (wasRunning)
        {
            RunningStateChanged?.Invoke(null, false);
        }
    }

    private void StartCallAnswerMonitor()
    {
        _callMonitorCts?.Cancel();
        _callMonitorCts?.Dispose();
        _callMonitorCts = new CancellationTokenSource();
        var ct = _callMonitorCts.Token;

        var initialMode = _audioManager?.Mode ?? Mode.Normal;
        bool startedInCommunication = initialMode == Mode.InCommunication;

        _ = Task.Run(async () =>
        {
            var startedAt = DateTime.UtcNow;
            while (!ct.IsCancellationRequested && IsRunning)
            {
                try
                {
                    await Task.Delay(250, ct);

                    var mode = _audioManager?.Mode ?? Mode.Normal;
                    bool answeredGsm = mode == Mode.InCall;
                    bool answeredVoip = mode == Mode.InCommunication && !startedInCommunication;
                    bool timedOut = (DateTime.UtcNow - startedAt) > TimeSpan.FromSeconds(90);

                    if (answeredGsm || answeredVoip || timedOut)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[WakeAlert Call] Auto-stop siren (mode={mode}, timeout={timedOut})");
                        new Handler(Looper.MainLooper!).Post(StopSirenAndSelf);
                        break;
                    }
                }
                catch (System.OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    break;
                }
            }
        }, ct);
    }

    private void StartVibration()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            var manager = GetSystemService(VibratorManagerService) as VibratorManager;
            _vibrator = manager?.DefaultVibrator;
        }
        else
        {
#pragma warning disable CA1422
            _vibrator = GetSystemService(VibratorService) as Vibrator;
#pragma warning restore CA1422
        }

        if (_vibrator is null || !_vibrator.HasVibrator)
            return;

        // 0 мс пауза -> 700 мс вибро -> 400 мс пауза (цикл с индекса 0)
        long[] pattern = [0, 700, 400];

        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var effect = VibrationEffect.CreateWaveform(pattern, 0);
            var attrs = VibrationAttributes.CreateForUsage((int)VibrationAttributesUsageType.Alarm);
            if (effect is not null && attrs is not null)
            {
                _vibrator.Vibrate(effect, attrs);
            }
        }
        else if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var effect = VibrationEffect.CreateWaveform(pattern, 0);
            var audioAttrs = new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Alarm)!
                .SetContentType(AudioContentType.Sonification)!
                .Build();
            if (effect is not null)
            {
#pragma warning disable CA1422
                _vibrator.Vibrate(effect, audioAttrs);
#pragma warning restore CA1422
            }
        }
    }

    private void StopVibration()
    {
        _vibrator?.Cancel();
        _vibrator = null;
    }

    private void RestoreVolume()
    {
        if (_audioManager is not null && _previousAlarmVolume.HasValue)
        {
            try
            {
                _audioManager.SetStreamVolume(
                    AndroidStream.Alarm,
                    _previousAlarmVolume.Value,
                    (VolumeNotificationFlags)0);
            }
            catch (Java.Lang.SecurityException)
            {
            }
            finally
            {
                _previousAlarmVolume = null;
            }
        }
    }

    private void AcquireWakeLock()
    {
        var powerManager = GetSystemService(PowerService) as PowerManager;
        if (powerManager is null)
            return;

        _wakeLock ??= powerManager.NewWakeLock(WakeLockFlags.Partial, "WakeAlertApp::SirenWakeLock");

        if (_wakeLock is not null && !_wakeLock.IsHeld)
        {
            _wakeLock.Acquire(10 * 60 * 1000L);
        }
    }

    private void ReleaseWakeLock()
    {
        if (_wakeLock is not null && _wakeLock.IsHeld)
        {
            _wakeLock.Release();
        }
    }
}