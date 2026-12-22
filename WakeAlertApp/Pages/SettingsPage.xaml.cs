using WakeAlertApp.Models;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public partial class SettingsPage : ContentPage
{
    private readonly ISirenService _sirenService;
    private readonly IAlarmPermissionsService _permissionsService;
    private readonly IBillingClient _billingClient;
    private CancellationTokenSource? _countdownCts;
    private Window? _attachedWindow;
    private bool _isLoadingVolume;
    private bool _suppressDebugSwitch;

    public SettingsPage(
        ISirenService sirenService,
        IAlarmPermissionsService permissionsService,
        IBillingClient billingClient)
    {
        InitializeComponent();
        _sirenService = sirenService;
        _permissionsService = permissionsService;
        _billingClient = billingClient;

#if DEBUG
        DebugProCard.IsVisible = true;
#endif

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPageLoaded(object? sender, EventArgs e)
    {
        if (Window is not null && _attachedWindow != Window)
        {
            if (_attachedWindow is not null)
                _attachedWindow.Activated -= OnWindowActivated;

            _attachedWindow = Window;
            _attachedWindow.Activated += OnWindowActivated;
        }
    }

    private void OnPageUnloaded(object? sender, EventArgs e)
    {
        if (_attachedWindow is not null)
        {
            _attachedWindow.Activated -= OnWindowActivated;
            _attachedWindow = null;
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshPermissionsUi);

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _sirenService.StateChanged += OnSirenStateChanged;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;

        RefreshLanguageButtons();
        RefreshPermissionsUi();
        RefreshPlanBannerUi();
        UpdateTestUi(_sirenService.IsPlaying);

        _isLoadingVolume = true;
        int savedVolume = AppSettings.AlarmVolumePercent;
        VolumeSlider.Value = savedVolume;
        VolumeValueLabel.Text = $"{savedVolume}%";
        _isLoadingVolume = false;

        await _billingClient.SyncStatusAsync();
        RefreshPlanBannerUi();
    }

    protected override void OnDisappearing()
    {
        _sirenService.StateChanged -= OnSirenStateChanged;
        LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
        base.OnDisappearing();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            RefreshLanguageButtons();
            RefreshPermissionsUi();
            RefreshPlanBannerUi();
            UpdateTestUi(_sirenService.IsPlaying);
        });
    }

    private void RefreshPlanBannerUi()
    {
        var loc = LocalizationManager.Instance;
        bool isPro = AppSettings.IsPro;

        if (isPro)
        {
            PlanBannerCard.BackgroundColor = Color.FromArgb("#06281E");
            PlanBannerCard.Stroke = Color.FromArgb("#059669");
            PlanBannerTitle.Text = loc["PlanProName"];
            var until = AppSettings.ProExpiresAtUtc?.ToLocalTime() ?? DateTime.Now.AddDays(30);
            PlanBannerSubtitle.Text = string.Format(loc["PlanProActiveUntilFormat"], until);

            PlanBannerPill.BackgroundColor = Color.FromArgb("#065F46");
            PlanBannerPill.Stroke = Color.FromArgb("#10B981");
            PlanBannerPillLabel.Text = "PRO";
            PlanBannerPillLabel.TextColor = Color.FromArgb("#34D399");
        }
        else
        {
            PlanBannerCard.BackgroundColor = Color.FromArgb("#151C2B");
            PlanBannerCard.Stroke = Color.FromArgb("#334155");
            PlanBannerTitle.Text = loc["PlanFreeName"];
            PlanBannerSubtitle.Text = loc["PlanFreeShortDesc"];

            PlanBannerPill.BackgroundColor = Color.FromArgb("#451A03");
            PlanBannerPill.Stroke = Color.FromArgb("#B45309");
            PlanBannerPillLabel.Text = loc["UpgradeBadge"];
            PlanBannerPillLabel.TextColor = Color.FromArgb("#FBBF24");
        }

#if DEBUG
        _suppressDebugSwitch = true;
        DebugProSwitch.IsToggled = isPro;
        _suppressDebugSwitch = false;
#endif
    }

    private async void OnOpenPaywallTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PushAsync(new ProPaywallPage(_billingClient));
    }

    private async void OnDebugProToggled(object? sender, ToggledEventArgs e)
    {
        if (_suppressDebugSwitch) return;
        TriggerHaptic();

        bool ok = await _billingClient.DevToggleProAsync(e.Value);
        if (!ok)
        {
            // Офлайн-фоллбэк, если сервер сейчас не запущен
            AppSettings.ApplyServerBillingStatus(
                e.Value,
                e.Value ? DateTime.UtcNow.AddDays(30) : null,
                e.Value ? "WAKE-DEV0-TEST-0001" : null);
        }

        RefreshPlanBannerUi();
    }

    private void RefreshLanguageButtons()
    {
        var current = LocalizationManager.Instance.CurrentLanguageCode;
        StyleLangButton(LangEnBtn, current == "en");
        StyleLangButton(LangRuBtn, current == "ru");
        StyleLangButton(LangUkBtn, current == "uk");
    }

    private static void StyleLangButton(Button btn, bool selected)
    {
        btn.BackgroundColor = selected ? Color.FromArgb("#3B82F6") : Colors.Transparent;
        btn.TextColor = selected ? Colors.White : Color.FromArgb("#94A3B8");
    }

    private void RefreshPermissionsUi()
    {
        bool hasListener = _permissionsService.HasNotificationListenerAccess();
        SetBadge(NotifBadge, NotifBadgeLabel, _permissionsService.HasNotificationPermission());
        SetBadge(FullScreenBadge, FullScreenBadgeLabel, _permissionsService.CanUseFullScreenIntent());
        SetBadge(ListenerBadge, ListenerBadgeLabel, hasListener);

        // Показываем подсказку про ограниченные настройки APK, только пока доступ не выдан
        ApkRestrictedHintCard.IsVisible = !hasListener && OperatingSystem.IsAndroidVersionAtLeast(33);
    }

    private static void SetBadge(Border badge, Label label, bool granted)
    {
        var loc = LocalizationManager.Instance;
        if (granted)
        {
            badge.BackgroundColor = Color.FromArgb("#064E3B");
            label.TextColor = Color.FromArgb("#34D399");
            label.Text = loc["GrantedBadge"];
        }
        else
        {
            badge.BackgroundColor = Color.FromArgb("#451A03");
            label.TextColor = Color.FromArgb("#FBBF24");
            label.Text = loc["RequiredBadge"];
        }
    }

    private void OnOpenAppInfoClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        AppInfo.Current.ShowSettingsUI();
    }

    private async void OnBackTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PopAsync();
    }

    private void OnLangEnClicked(object? sender, EventArgs e) { TriggerHaptic(); LocalizationManager.Instance.SetLanguage("en"); }
    private void OnLangRuClicked(object? sender, EventArgs e) { TriggerHaptic(); LocalizationManager.Instance.SetLanguage("ru"); }
    private void OnLangUkClicked(object? sender, EventArgs e) { TriggerHaptic(); LocalizationManager.Instance.SetLanguage("uk"); }

    private async void OnNotificationsPermTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await _permissionsService.RequestNotificationPermissionAsync();
        RefreshPermissionsUi();
    }

    private void OnFullScreenPermTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        _permissionsService.OpenFullScreenIntentSettings();
    }

    private void OnListenerPermTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        _permissionsService.OpenNotificationListenerSettings();
    }

    private void OnSirenStateChanged(object? sender, bool isPlaying) =>
        MainThread.BeginInvokeOnMainThread(() => UpdateTestUi(isPlaying));

    private void UpdateTestUi(bool isPlaying)
    {
        var loc = LocalizationManager.Instance;
        if (isPlaying)
        {
            TestStatusLabel.Text = loc["StatusActive"];
            TestStatusLabel.TextColor = Color.FromArgb("#EF4444");
            DelayedTestButton.IsVisible = false;
            StopTestButton.IsVisible = true;
        }
        else
        {
            TestStatusLabel.Text = loc["StatusWaiting"];
            TestStatusLabel.TextColor = Color.FromArgb("#10B981");
            DelayedTestButton.IsVisible = true;
            StopTestButton.IsVisible = false;
        }
    }

    private async void OnDelayedTestClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        _countdownCts?.Cancel();
        _countdownCts = new CancellationTokenSource();
        var token = _countdownCts.Token;

        DelayedTestButton.IsVisible = false;
        StopTestButton.IsVisible = true;

        try
        {
            for (int seconds = 5; seconds > 0; seconds--)
            {
                int current = seconds;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    TestStatusLabel.Text = $"⏱ {current}s...";
                    TestStatusLabel.TextColor = Color.FromArgb("#F59E0B");
                });
                await Task.Delay(1000, token).ConfigureAwait(false);
            }

            await _sirenService.StartAsync(new AlarmPayload
            {
                Title = "BTC/USDT +8.4%",
                Message = "Test DND breakthrough alert",
                Source = AlarmSource.Test
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            MainThread.BeginInvokeOnMainThread(() => UpdateTestUi(false));
        }
    }

    private async void OnStopClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        _countdownCts?.Cancel();
        await _sirenService.StopAsync();
    }

    private static void TriggerHaptic()
    {
        if (HapticFeedback.Default.IsSupported)
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }

    private void OnVolumeSliderChanged(object? sender, ValueChangedEventArgs e)
    {
        if (_isLoadingVolume)
            return;

        int percent = Math.Clamp(
            (int)Math.Round(e.NewValue),
            AppSettings.MinAlarmVolumePercent,
            AppSettings.MaxAlarmVolumePercent);

        VolumeValueLabel.Text = $"{percent}%";
        AppSettings.AlarmVolumePercent = percent;
    }

    private async void OnUserAgreementTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PushAsync(new UserAgreementPage(isReadOnly: true));
    }
}