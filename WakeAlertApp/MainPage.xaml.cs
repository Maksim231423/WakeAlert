using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Models;
using WakeAlertApp.Pages;
using WakeAlertApp.Services;

namespace WakeAlertApp;

public partial class MainPage : ContentPage
{
    private readonly ISirenService _sirenService;
    private readonly IAlarmPermissionsService _permissionsService;
    private readonly IRuleRepository _ruleRepository;
    private readonly IInstalledAppsService _installedAppsService;
    private readonly ICloudAlertClient _cloudClient;
    private readonly IPushTokenService _pushTokenService;

    private Window? _attachedWindow;
    private CancellationTokenSource? _pulseCts;
    private Dictionary<string, InstalledAppInfo> _appsByPackage = new(StringComparer.OrdinalIgnoreCase);
    private List<AlertRule> _rules = [];

    public MainPage(
        ISirenService sirenService,
        IAlarmPermissionsService permissionsService,
        IRuleRepository ruleRepository,
        IInstalledAppsService installedAppsService,
        ICloudAlertClient cloudClient,
        IPushTokenService pushTokenService)
    {
        InitializeComponent();
        _sirenService = sirenService;
        _permissionsService = permissionsService;
        _ruleRepository = ruleRepository;
        _installedAppsService = installedAppsService;
        _cloudClient = cloudClient;
        _pushTokenService = pushTokenService;


        _sirenService.StateChanged += OnSirenStateChanged;
        LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;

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
        MainThread.BeginInvokeOnMainThread(RefreshGuardCard);

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        ActiveSirenBanner.IsVisible = _sirenService.IsPlaying;

        if (_appsByPackage.Count == 0)
        {
            var apps = await _installedAppsService.GetInstalledAppsAsync();
            _appsByPackage = apps.ToDictionary(a => a.PackageName, StringComparer.OrdinalIgnoreCase);
        }

        _ = _pushTokenService.SyncTokenWithServerAsync();
        await LoadRulesAsync();
        StartPulseAnimation();
    }

    protected override void OnDisappearing()
    {
        _pulseCts?.Cancel();
        base.OnDisappearing();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(async () => await LoadRulesAsync());
    }

    private void OnSirenStateChanged(object? sender, bool isPlaying)
    {
        MainThread.BeginInvokeOnMainThread(() => ActiveSirenBanner.IsVisible = isPlaying);
    }

    private async Task LoadRulesAsync()
    {
        _rules = await _ruleRepository.GetAllAsync();
        RulesCountLabel.Text = _rules.Count.ToString();

        RefreshGuardCard();
        RenderRuleCards();
    }

    private bool HasAllPermissions() =>
        _permissionsService.HasNotificationPermission() &&
        _permissionsService.CanUseFullScreenIntent() &&
        _permissionsService.HasNotificationListenerAccess();

    private void RefreshGuardCard()
    {
        var loc = LocalizationManager.Instance;
        bool permsOk = HasAllPermissions();
        int activeCount = _rules.Count(r => r.IsEnabled);

        if (!permsOk)
        {
            GuardStatusCard.Stroke = Color.FromArgb("#78350F");
            StatusDot.Fill = Color.FromArgb("#F59E0B");
            PulseRing.Fill = Color.FromArgb("#F59E0B");
            GuardTitleLabel.Text = loc["GuardSetupTitle"];
            GuardSubtitleLabel.Text = loc["GuardSetupSubtitle"];
            GuardActionPill.IsVisible = true;
        }
        else if (activeCount == 0)
        {
            GuardStatusCard.Stroke = Color.FromArgb("#242D3D");
            StatusDot.Fill = Color.FromArgb("#64748B");
            PulseRing.Fill = Color.FromArgb("#64748B");
            GuardTitleLabel.Text = loc["GuardIdleTitle"];
            GuardSubtitleLabel.Text = loc["GuardIdleSubtitle"];
            GuardActionPill.IsVisible = false;
        }
        else
        {
            GuardStatusCard.Stroke = Color.FromArgb("#065F46");
            StatusDot.Fill = Color.FromArgb("#10B981");
            PulseRing.Fill = Color.FromArgb("#10B981");
            GuardTitleLabel.Text = loc["GuardActiveTitle"];
            GuardSubtitleLabel.Text = string.Format(loc["GuardActiveSubtitle"], activeCount);
            GuardActionPill.IsVisible = false;
        }
    }

    private void RenderRuleCards()
    {
        RulesListContainer.Children.Clear();
        EmptyStateCard.IsVisible = _rules.Count == 0;

        foreach (var rule in _rules)
        {
            RulesListContainer.Children.Add(BuildRuleCard(rule));
        }
    }

    private View BuildRuleCard(AlertRule rule)
    {
        var cloudConfig = rule.SourceType == RuleSourceType.CloudCrypto
            ? CloudRuleConfig.FromJson(rule.CloudConfigJson)
            : null;

        var cardGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(44),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12,
            Padding = new Thickness(14, 14)
        };

        // 1. Иконка источника (облачная крипта / приложение / любое приложение)
        View iconView;
        if (rule.SourceType == RuleSourceType.CloudCrypto)
        {
            iconView = new Border
            {
                WidthRequest = 42,
                HeightRequest = 42,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#1E1B4B"),
                Stroke = Color.FromArgb("#4338CA"),
                StrokeThickness = 1,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = cloudConfig?.AlertType == CloudAlertType.WhaleWalletMove ? "🐋" : "⚡",
                    FontSize = 19,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };
        }
        else if (!string.IsNullOrWhiteSpace(rule.PackageName) &&
                 _appsByPackage.TryGetValue(rule.PackageName, out var appInfo) &&
                 appInfo.HasIcon)
        {
            iconView = new Border
            {
                WidthRequest = 42,
                HeightRequest = 42,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#1B2230"),
                StrokeThickness = 0,
                Padding = 5,
                VerticalOptions = LayoutOptions.Center,
                Content = new Image { Source = appInfo.IconSource, Aspect = Aspect.AspectFit }
            };
        }
        else
        {
            iconView = new Border
            {
                WidthRequest = 42,
                HeightRequest = 42,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb("#172554"),
                StrokeThickness = 0,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = "*",
                    TextColor = Color.FromArgb("#60A5FA"),
                    FontSize = 22,
                    FontAttributes = FontAttributes.Bold,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };
        }

        // 2. Текст и чипы
        var textStack = new VerticalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center };

        var titleLabel = new Label
        {
            Text = rule.Name,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            TextColor = rule.IsEnabled ? Color.FromArgb("#F8FAFC") : Color.FromArgb("#64748B"),
            LineBreakMode = LineBreakMode.TailTruncation
        };
        textStack.Children.Add(titleLabel);

        var chipsRow = new FlexLayout
        {
            Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
            Direction = Microsoft.Maui.Layouts.FlexDirection.Row
        };

        if (rule.SourceType == RuleSourceType.CloudCrypto)
        {
            chipsRow.Children.Add(MakeChip("CLOUD 24/7", "#1E1B4B", "#A5B4FC"));

            if (cloudConfig is not null)
            {
                var summary = cloudConfig.AlertType == CloudAlertType.WhaleWalletMove
                    ? $"{cloudConfig.Symbol} ≥ {cloudConfig.TargetValue}"
                    : $"{cloudConfig.Symbol} • {cloudConfig.AlertType}";
                chipsRow.Children.Add(MakeChip(summary, "#172554", "#60A5FA"));
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(rule.SenderFilter))
                chipsRow.Children.Add(MakeChip($"@{rule.SenderFilter}", "#1E293B", "#93C5FD"));

            if (!string.IsNullOrWhiteSpace(rule.IncludeKeywords))
                chipsRow.Children.Add(MakeChip(rule.IncludeKeywords, "#172554", "#60A5FA"));

            if (!string.IsNullOrWhiteSpace(rule.ExcludeKeywords))
                chipsRow.Children.Add(MakeChip($"-{rule.ExcludeKeywords}", "#2B1216", "#FCA5A5"));

            var scheduleText = rule.UseSchedule ? $"{rule.ScheduleStart}–{rule.ScheduleEnd}" : "24/7";
            chipsRow.Children.Add(MakeChip(scheduleText, "#1B2230", "#94A3B8"));
        }

        textStack.Children.Add(chipsRow);

        // 3. Тумблер активности
        var toggle = new Switch
        {
            IsToggled = rule.IsEnabled,
            OnColor = Color.FromArgb("#3B82F6"),
            ThumbColor = Colors.White,
            VerticalOptions = LayoutOptions.Center
        };

        var cardBorder = new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            BackgroundColor = Color.FromArgb("#131822"),
            Stroke = Color.FromArgb(rule.IsEnabled ? "#242D3D" : "#181E2B"),
            StrokeThickness = 1,
            Opacity = rule.IsEnabled ? 1.0 : 0.72,
            Content = cardGrid
        };

        toggle.Toggled += async (_, args) =>
        {
            TriggerHaptic();
            rule.IsEnabled = args.Value;
            await _ruleRepository.SaveAsync(rule);

            if (rule.SourceType == RuleSourceType.CloudCrypto &&
                cloudConfig?.ServerRuleId is int serverId)
            {
                await _cloudClient.SetRuleEnabledAsync(serverId, rule.IsEnabled);
            }

            titleLabel.TextColor = rule.IsEnabled ? Color.FromArgb("#F8FAFC") : Color.FromArgb("#64748B");
            cardBorder.Stroke = Color.FromArgb(rule.IsEnabled ? "#242D3D" : "#181E2B");
            cardBorder.Opacity = rule.IsEnabled ? 1.0 : 0.72;
            RefreshGuardCard();
        };

        // Нажатие по карточке открывает редактирование
        async void OpenEditor(object? _, TappedEventArgs __)
        {
            TriggerHaptic();
            await Navigation.PushAsync(new RuleEditorPage(_ruleRepository, _installedAppsService, _cloudClient, rule));
        }

        var textTap = new TapGestureRecognizer();
        textTap.Tapped += OpenEditor;
        textStack.GestureRecognizers.Add(textTap);

        var iconTap = new TapGestureRecognizer();
        iconTap.Tapped += OpenEditor;
        iconView.GestureRecognizers.Add(iconTap);

        cardGrid.Add(iconView, 0, 0);
        cardGrid.Add(textStack, 1, 0);
        cardGrid.Add(toggle, 2, 0);

        return cardBorder;
    }

    private static string FormatCloudSummary(CloudRuleConfig cfg) => cfg.AlertType switch
    {
        CloudAlertType.PriceAbove => $"{cfg.Symbol} ≥ ${cfg.TargetValue:N2}",
        CloudAlertType.PriceBelow => $"{cfg.Symbol} ≤ ${cfg.TargetValue:N2}",
        CloudAlertType.PumpDumpPercent => $"{cfg.Symbol} ±{cfg.TargetValue}% ({cfg.WindowMinutes}m)",
        CloudAlertType.OrderBookWallUsd => $"{cfg.Symbol} Wall ≥ ${cfg.TargetValue:N0}",
        CloudAlertType.OrderBookVolumeSpike => $"{cfg.Symbol} Depth +{cfg.TargetValue}% ({cfg.WindowMinutes}m)",
        CloudAlertType.WhaleWalletMove => $"Whale ≥ {cfg.TargetValue} BTC",
        _ => cfg.Symbol
    };

    private static View MakeChip(string text, string bgHex, string fgHex)
    {
        return new Border
        {
            StrokeShape = new RoundRectangle { CornerRadius = 7 },
            BackgroundColor = Color.FromArgb(bgHex),
            StrokeThickness = 0,
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Content = new Label
            {
                Text = text,
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb(fgHex),
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1
            }
        };
    }

    private void StartPulseAnimation()
    {
        _pulseCts?.Cancel();
        _pulseCts = new CancellationTokenSource();
        var token = _pulseCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await MainThread.InvokeOnMainThreadAsync(async () =>
                    {
                        if (token.IsCancellationRequested) return;
                        await Task.WhenAll(
                            PulseRing.ScaleTo(1.35, 1100, Easing.SinInOut),
                            PulseRing.FadeTo(0.06, 1100, Easing.SinInOut));

                        if (token.IsCancellationRequested) return;
                        await Task.WhenAll(
                            PulseRing.ScaleTo(0.95, 1100, Easing.SinInOut),
                            PulseRing.FadeTo(0.28, 1100, Easing.SinInOut));
                    });
                }
                catch
                {
                    break;
                }
            }
        }, token);
    }

    private async void OnSettingsTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PushAsync(new SettingsPage(_sirenService, _permissionsService));
    }

    private async void OnGuardCardTapped(object? sender, TappedEventArgs e)
    {
        if (!HasAllPermissions())
        {
            TriggerHaptic();
            await Navigation.PushAsync(new SettingsPage(_sirenService, _permissionsService));
        }
    }

    private async void OnFabTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PushAsync(new RuleEditorPage(_ruleRepository, _installedAppsService, _cloudClient));
    }

    private async void OnAddRuleClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await Navigation.PushAsync(new RuleEditorPage(_ruleRepository, _installedAppsService, _cloudClient));
    }

    private async void OnStopSirenClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await _sirenService.StopAsync();
    }

    private static void TriggerHaptic()
    {
        if (HapticFeedback.Default.IsSupported)
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }
}