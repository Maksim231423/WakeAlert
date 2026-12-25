using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Models;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public partial class RuleEditorPage : ContentPage
{
    private readonly IRuleRepository _ruleRepository;
    private readonly IInstalledAppsService _installedAppsService;
    private readonly ICloudAlertClient _cloudClient;
    private readonly IBillingClient _billingClient;
    private readonly AlertRule? _editingRule;

    private Dictionary<string, InstalledAppInfo> _appsByPackage = new(StringComparer.OrdinalIgnoreCase);
    private bool _appsLoaded;
    private bool _noExchangePopupShownThisVisit;

    private InstalledAppInfo? _selectedApp;
    private RuleSourceType _activeSource = RuleSourceType.Notification;
    private CallRuleConfig _callConfig = new();
    private CloudAlertType _selectedCryptoType = CloudAlertType.PriceAbove;
    private CryptoExchange _selectedExchange = CryptoExchange.Binance;
    private MarketType _selectedMarket = MarketType.Spot;
    private AlertSideFilter _selectedSide = AlertSideFilter.Any;
    private int _cooldownSeconds = 60;
    private int _windowMinutes = 5;
    private bool _isOverlayAnimating;

    private sealed record TriggerOptionMeta(
        CloudAlertType Type,
        string TitleKey,
        string DescKey,
        string IconFile,
        string IconBgHex,
        string IconBorderHex,
        bool IsPro);

    private static readonly TriggerOptionMeta[] TriggerOptions =
    [
        new(CloudAlertType.PriceAbove, "CryptoTypePriceAbove", "CryptoDescPriceAbove", "trigger_price_above.png", "#112621", "#1F4D40", false),
        new(CloudAlertType.PriceBelow, "CryptoTypePriceBelow", "CryptoDescPriceBelow", "trigger_price_below.png", "#2A1519", "#57252B", false),
        new(CloudAlertType.PumpDumpPercent, "CryptoTypePumpDump", "CryptoDescPumpDump", "trigger_pump_dump.png", "#241F16", "#4A3E26", true),
        new(CloudAlertType.Liquidation, "CryptoTypeLiquidation", "CryptoDescLiquidation", "trigger_liquidation.png", "#2A1519", "#57252B", true),
        new(CloudAlertType.OrderBookWallUsd, "CryptoTypeWall", "CryptoDescWall", "trigger_wall.png", "#1A243B", "#304778", true),
        new(CloudAlertType.OrderBookVolumeSpike, "CryptoTypeDepthSpike", "CryptoDescDepthSpike", "trigger_depth_spike.png", "#1A243B", "#304778", true),
        new(CloudAlertType.WhaleWalletMove, "CryptoTypeWhale", "CryptoDescWhale", "trigger_whale.png", "#112621", "#1F4D40", true)
    ];

    public RuleEditorPage(
        IRuleRepository ruleRepository,
        IInstalledAppsService installedAppsService,
        ICloudAlertClient cloudClient,
        IBillingClient billingClient,
        AlertRule? editingRule = null)
    {
        InitializeComponent();
        _ruleRepository = ruleRepository;
        _installedAppsService = installedAppsService;
        _cloudClient = cloudClient;
        _billingClient = billingClient;
        _editingRule = editingRule;

        var loc = LocalizationManager.Instance;
        HeaderTitleLabel.Text = _editingRule is null ? loc["EditorNewTitle"] : loc["EditorEditTitle"];
        DeleteHeaderButton.IsVisible = _editingRule is not null;

        StartTimePicker.Time = new TimeSpan(23, 0, 0);
        EndTimePicker.Time = new TimeSpan(7, 0, 0);
        CallStartTimePicker.Time = new TimeSpan(23, 0, 0);
        CallEndTimePicker.Time = new TimeSpan(7, 0, 0);

        PopulateFromEditingRule();
        UpdateCryptoDynamicFields();
        RefreshMarketButtons();
        RefreshSideButtons();
        RefreshCooldownButtons();
        RefreshWindowButtons();
        RefreshCallChannelButtons();
    }

    protected override bool OnBackButtonPressed()
    {
        if (NoExchangePopupOverlay.IsVisible)
        {
            _ = CloseNoExchangePopupAsync();
            return true;
        }
        if (ExchangeSheetOverlay.IsVisible)
        {
            _ = CloseExchangeSheetAsync();
            return true;
        }
        if (TriggerSheetOverlay.IsVisible)
        {
            _ = CloseTriggerSheetAsync();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        var apps = await _installedAppsService.GetInstalledAppsAsync(forceRefresh: _appsLoaded);
        _appsByPackage = apps.ToDictionary(a => a.PackageName, StringComparer.OrdinalIgnoreCase);
        _appsLoaded = true;

        if (_editingRule is null)
        {
            var firstInstalled = ExchangeCatalog.All.FirstOrDefault(ex =>
                ex.IsMonitoringSupported && ExchangeCatalog.FindInstalledApp(ex, _appsByPackage) is not null);
            if (firstInstalled is not null)
                _selectedExchange = firstInstalled.Exchange;
        }

        if (_editingRule is not null &&
            _editingRule.SourceType == RuleSourceType.Notification &&
            !string.IsNullOrWhiteSpace(_editingRule.PackageName) &&
            _selectedApp is null &&
            _appsByPackage.TryGetValue(_editingRule.PackageName, out var foundApp))
        {
            _selectedApp = foundApp;
            UpdateSelectedAppUi();
        }

        UpdateSelectedExchangeUi();

        if (_activeSource == RuleSourceType.CloudCrypto)
            await MaybeShowNoExchangePopupAsync();
    }

    private void PopulateFromEditingRule()
    {
        if (_editingRule is null)
        {
            SelectSourceTab(RuleSourceType.Notification);
            UpdateSelectedAppUi();
            return;
        }

        _cooldownSeconds = _editingRule.CooldownSeconds > 0 ? _editingRule.CooldownSeconds : 60;

        if (_editingRule.SourceType == RuleSourceType.CloudCrypto)
        {
            SelectSourceTab(RuleSourceType.CloudCrypto);
            SourceNotifBtn.IsEnabled = false;
            SourceCallBtn.IsEnabled = false;

            CryptoNameEntry.Text = _editingRule.Name;
            var cfg = CloudRuleConfig.FromJson(_editingRule.CloudConfigJson);
            if (cfg is not null)
            {
                _selectedCryptoType = cfg.AlertType;
                _selectedExchange = cfg.Exchange;
                _selectedMarket = cfg.AlertType == CloudAlertType.Liquidation ? MarketType.Futures : cfg.Market;
                _selectedSide = cfg.SideFilter;

                if (cfg.AlertType == CloudAlertType.WhaleWalletMove)
                {
                    CryptoCoinEntry.Text = string.IsNullOrWhiteSpace(cfg.Symbol) ? "BTC" : cfg.Symbol;
                    CryptoWalletEntry.Text = cfg.WalletAddress;
                }
                else
                {
                    CryptoSymbolEntry.Text = string.IsNullOrWhiteSpace(cfg.Symbol) ? "BTCUSDT" : cfg.Symbol;
                }

                CryptoTargetEntry.Text = cfg.TargetValue.ToString(CultureInfo.InvariantCulture);
                if (cfg.TargetPrice > 0)
                    CryptoWallPriceEntry.Text = cfg.TargetPrice.ToString(CultureInfo.InvariantCulture);

                _windowMinutes = cfg.WindowMinutes > 0 ? cfg.WindowMinutes : 5;
            }
            return;
        }

        if (_editingRule.SourceType == RuleSourceType.IncomingCall)
        {
            SelectSourceTab(RuleSourceType.IncomingCall);
            SourceNotifBtn.IsEnabled = false;
            SourceCryptoBtn.IsEnabled = false;

            CallNameEntry.Text = _editingRule.Name;
            CallContactEntry.Text = _editingRule.SenderFilter;
            _callConfig = CallRuleConfig.FromJson(_editingRule.CallConfigJson);

            CallScheduleSwitch.IsToggled = _editingRule.UseSchedule;
            CallScheduleTimesGrid.IsVisible = _editingRule.UseSchedule;

            if (TimeSpan.TryParseExact(_editingRule.ScheduleStart, @"hh\:mm", CultureInfo.InvariantCulture, out var cStart))
                CallStartTimePicker.Time = cStart;
            if (TimeSpan.TryParseExact(_editingRule.ScheduleEnd, @"hh\:mm", CultureInfo.InvariantCulture, out var cEnd))
                CallEndTimePicker.Time = cEnd;

            return;
        }

        SelectSourceTab(RuleSourceType.Notification);
        SourceCallBtn.IsEnabled = false;
        SourceCryptoBtn.IsEnabled = false;

        NameEntry.Text = _editingRule.Name;
        SenderEntry.Text = _editingRule.SenderFilter;
        KeywordsEntry.Text = _editingRule.IncludeKeywords;
        ExcludeEntry.Text = _editingRule.ExcludeKeywords;
        ScheduleSwitch.IsToggled = _editingRule.UseSchedule;
        ScheduleTimesGrid.IsVisible = _editingRule.UseSchedule;

        if (TimeSpan.TryParseExact(_editingRule.ScheduleStart, @"hh\:mm", CultureInfo.InvariantCulture, out var start))
            StartTimePicker.Time = start;

        if (TimeSpan.TryParseExact(_editingRule.ScheduleEnd, @"hh\:mm", CultureInfo.InvariantCulture, out var end))
            EndTimePicker.Time = end;

        UpdateSelectedAppUi();
    }

    private void SelectSourceTab(RuleSourceType source)
    {
        _activeSource = source;

        StyleSegmentTab(SourceNotifBtn, source == RuleSourceType.Notification, "#1A243B", "#5E8BFF", "#304778");
        StyleSegmentTab(SourceCallBtn, source == RuleSourceType.IncomingCall, "#112621", "#36B389", "#1F4D40");
        StyleSegmentTab(SourceCryptoBtn, source == RuleSourceType.CloudCrypto, "#241F16", "#D4AF6A", "#4A3E26");

        NotificationFormContainer.IsVisible = source == RuleSourceType.Notification;
        CallFormContainer.IsVisible = source == RuleSourceType.IncomingCall;
        CryptoFormContainer.IsVisible = source == RuleSourceType.CloudCrypto;
        SaveFooter.IsVisible = true;
    }

    private static void StyleSegmentTab(Button btn, bool active, string bgHex, string fgHex, string strokeHex)
    {
        btn.BackgroundColor = active ? Color.FromArgb(bgHex) : Colors.Transparent;
        btn.TextColor = Color.FromArgb(active ? fgHex : "#8E98AB");
        btn.BorderColor = active ? Color.FromArgb(strokeHex) : Colors.Transparent;
        btn.BorderWidth = active ? 1 : 0;
    }

    private void OnSourceNotifClicked(object? sender, EventArgs e) { TriggerHaptic(); SelectSourceTab(RuleSourceType.Notification); }
    private void OnSourceCallClicked(object? sender, EventArgs e) { TriggerHaptic(); SelectSourceTab(RuleSourceType.IncomingCall); }

    private async void OnSourceCryptoClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        SelectSourceTab(RuleSourceType.CloudCrypto);
        await MaybeShowNoExchangePopupAsync();
    }

    // ============================================================
    // ФОРМА ЗВОНКОВ: КАНАЛЫ И РАСПИСАНИЕ
    // ============================================================
    private void OnToggleCallGsmClicked(object? sender, EventArgs e) { TriggerHaptic(); _callConfig.AllowGsm = !_callConfig.AllowGsm; RefreshCallChannelButtons(); }
    private void OnToggleCallTelegramClicked(object? sender, EventArgs e) { TriggerHaptic(); _callConfig.AllowTelegram = !_callConfig.AllowTelegram; RefreshCallChannelButtons(); }
    private void OnToggleCallWhatsAppClicked(object? sender, EventArgs e) { TriggerHaptic(); _callConfig.AllowWhatsApp = !_callConfig.AllowWhatsApp; RefreshCallChannelButtons(); }
    private void OnToggleCallViberClicked(object? sender, EventArgs e) { TriggerHaptic(); _callConfig.AllowViber = !_callConfig.AllowViber; RefreshCallChannelButtons(); }
    private void OnToggleCallInstagramClicked(object? sender, EventArgs e) { TriggerHaptic(); _callConfig.AllowInstagram = !_callConfig.AllowInstagram; RefreshCallChannelButtons(); }
    private void OnToggleCallOtherClicked(object? sender, EventArgs e) { TriggerHaptic(); _callConfig.AllowOtherSocial = !_callConfig.AllowOtherSocial; RefreshCallChannelButtons(); }

    private void RefreshCallChannelButtons()
    {
        StyleCallChip(CallGsmBtn, _callConfig.AllowGsm);
        StyleCallChip(CallTelegramBtn, _callConfig.AllowTelegram);
        StyleCallChip(CallWhatsAppBtn, _callConfig.AllowWhatsApp);
        StyleCallChip(CallViberBtn, _callConfig.AllowViber);
        StyleCallChip(CallInstagramBtn, _callConfig.AllowInstagram);
        StyleCallChip(CallOtherBtn, _callConfig.AllowOtherSocial);
    }

    private static void StyleCallChip(Button btn, bool active)
    {
        btn.BackgroundColor = active ? Color.FromArgb("#112621") : Color.FromArgb("#1B212E");
        btn.TextColor = active ? Color.FromArgb("#36B389") : Color.FromArgb("#8E98AB");
        btn.BorderColor = active ? Color.FromArgb("#1F4D40") : Color.FromArgb("#252C3D");
        btn.BorderWidth = 1;
    }

    private void OnCallScheduleToggled(object? sender, ToggledEventArgs e)
    {
        TriggerHaptic();
        CallScheduleTimesGrid.IsVisible = e.Value;
    }

    // ============================================================
    // POPUP: ПРЕДЛОЖЕНИЕ УСТАНОВИТЬ БИРЖУ, ЕСЛИ НИ ОДНА НЕ НАЙДЕНА
    // ============================================================
    private async Task MaybeShowNoExchangePopupAsync()
    {
        if (!_appsLoaded || _noExchangePopupShownThisVisit || _editingRule is not null)
            return;

        if (ExchangeCatalog.HasAnyInstalledExchange(_appsByPackage))
            return;

        var config = _billingClient.LastAppConfig ?? await _billingClient.GetAppConfigAsync();
        var availableWithLinks = ExchangeCatalog.All
            .Where(ex => !string.IsNullOrWhiteSpace(config?.GetExchangeReferralUrl(ex.Exchange)))
            .ToList();

        if (availableWithLinks.Count == 0)
            return;

        _noExchangePopupShownThisVisit = true;
        RenderNoExchangePopupItems(config!, availableWithLinks);
        await OpenNoExchangePopupAsync();
    }

    private void RenderNoExchangePopupItems(AppRemoteConfigDto config, IReadOnlyList<ExchangeInfo> exchanges)
    {
        var loc = LocalizationManager.Instance;
        NoExchangePopupList.Children.Clear();

        foreach (var ex in exchanges)
        {
            var refUrl = config.GetExchangeReferralUrl(ex.Exchange);
            if (string.IsNullOrWhiteSpace(refUrl))
                continue;

            var grid = new Grid
            {
                ColumnDefinitions =
            {
                new ColumnDefinition(38),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
                ColumnSpacing = 12,
                Padding = new Thickness(12, 11)
            };

            var iconBox = new Border
            {
                WidthRequest = 38,
                HeightRequest = 38,
                StrokeShape = new RoundRectangle { CornerRadius = 11 },
                BackgroundColor = Color.FromArgb("#131720"),
                Stroke = Color.FromArgb("#252C3D"),
                StrokeThickness = 1,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = ex.ShortGlyph,
                    TextColor = Color.FromArgb("#F1F4F9"),
                    FontSize = 13,
                    FontAttributes = FontAttributes.Bold,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };

            var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            textStack.Children.Add(new Label
            {
                Text = ex.DisplayName,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#F1F4F9")
            });
            textStack.Children.Add(new Label
            {
                Text = ex.IsMonitoringSupported ? "Spot & Futures" : loc["ExchangeSoonBadge"],
                FontSize = 11,
                TextColor = Color.FromArgb("#8E98AB")
            });

            var installPill = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 20 },
                BackgroundColor = Color.FromArgb("#1A243B"),
                Stroke = Color.FromArgb("#304778"),
                StrokeThickness = 1,
                Padding = new Thickness(12, 6),
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = loc["ExchangeInstallBtn"],
                    FontSize = 11,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Color.FromArgb("#5E8BFF")
                }
            };

            grid.Add(iconBox, 0, 0);
            grid.Add(textStack, 1, 0);
            grid.Add(installPill, 2, 0);

            var card = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 14 },
                BackgroundColor = Color.FromArgb("#1B212E"),
                Stroke = Color.FromArgb("#252C3D"),
                StrokeThickness = 1,
                Content = grid
            };

            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                TriggerHaptic();
                await OpenReferralLinkAsync(refUrl);
            };
            card.GestureRecognizers.Add(tap);

            NoExchangePopupList.Children.Add(card);
        }
    }

    private async Task OpenNoExchangePopupAsync()
    {
        if (_isOverlayAnimating) return;
        _isOverlayAnimating = true;

        NoExchangePopupBackdrop.Opacity = 0;
        NoExchangePopupCard.Opacity = 0;
        NoExchangePopupCard.Scale = 0.92;
        NoExchangePopupOverlay.IsVisible = true;

        await Task.WhenAll(
            NoExchangePopupBackdrop.FadeTo(1.0, 200, Easing.CubicOut),
            NoExchangePopupCard.FadeTo(1.0, 220, Easing.CubicOut),
            NoExchangePopupCard.ScaleTo(1.0, 240, Easing.CubicOut));

        _isOverlayAnimating = false;
    }

    private async Task CloseNoExchangePopupAsync()
    {
        if (_isOverlayAnimating || !NoExchangePopupOverlay.IsVisible) return;
        _isOverlayAnimating = true;

        await Task.WhenAll(
            NoExchangePopupBackdrop.FadeTo(0, 160, Easing.CubicIn),
            NoExchangePopupCard.FadeTo(0, 160, Easing.CubicIn),
            NoExchangePopupCard.ScaleTo(0.94, 160, Easing.CubicIn));

        NoExchangePopupOverlay.IsVisible = false;
        _isOverlayAnimating = false;
    }

    private async void OnCloseNoExchangePopupTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await CloseNoExchangePopupAsync();
    }

    private async void OnContinueWithoutInstallClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await CloseNoExchangePopupAsync();
    }

    // ============================================================
    // BOTTOM SHEET: ВЫБОР БИРЖИ (ИКОНКИ УСТАНОВЛЕННЫХ + РЕФ-ССЫЛКИ)
    // ============================================================
    private async void OnOpenExchangeSheetTapped(object? sender, TappedEventArgs e)
    {
        if (_isOverlayAnimating) return;
        TriggerHaptic();

        RenderExchangeSheetItems();
        await OpenExchangeSheetAsync();
    }

    private async void OnCloseExchangeSheetTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await CloseExchangeSheetAsync();
    }

    private async Task OpenExchangeSheetAsync()
    {
        _isOverlayAnimating = true;
        ExchangeSheetBackdrop.Opacity = 0;
        ExchangeSheetPanel.TranslationY = 480;
        ExchangeSheetOverlay.IsVisible = true;

        await Task.WhenAll(
            ExchangeSheetBackdrop.FadeTo(1.0, 220, Easing.CubicOut),
            ExchangeSheetPanel.TranslateTo(0, 0, 280, Easing.CubicOut));

        _isOverlayAnimating = false;
    }

    private async Task CloseExchangeSheetAsync()
    {
        if (_isOverlayAnimating || !ExchangeSheetOverlay.IsVisible) return;
        _isOverlayAnimating = true;

        await Task.WhenAll(
            ExchangeSheetBackdrop.FadeTo(0, 180, Easing.CubicIn),
            ExchangeSheetPanel.TranslateTo(0, 480, 220, Easing.CubicIn));

        ExchangeSheetOverlay.IsVisible = false;
        _isOverlayAnimating = false;
    }

    private void RenderExchangeSheetItems()
    {
        var loc = LocalizationManager.Instance;
        ExchangeSheetList.Children.Clear();

        var ordered = ExchangeCatalog.All
            .OrderByDescending(ex => ExchangeCatalog.FindInstalledApp(ex, _appsByPackage) is not null)
            .ThenByDescending(ex => ex.IsMonitoringSupported)
            .ToList();

        foreach (var ex in ordered)
        {
            var installedApp = ExchangeCatalog.FindInstalledApp(ex, _appsByPackage);
            bool isInstalled = installedApp is not null;
            bool isSelected = ex.Exchange == _selectedExchange && ex.IsMonitoringSupported;

            var rowGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(42),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 12,
                Padding = new Thickness(14, 12)
            };

            View iconView;
            if (isInstalled && installedApp!.HasIcon)
            {
                iconView = new Border
                {
                    WidthRequest = 42,
                    HeightRequest = 42,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 },
                    BackgroundColor = Color.FromArgb("#131720"),
                    Stroke = Color.FromArgb("#252C3D"),
                    StrokeThickness = 1,
                    Padding = 6,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Image { Source = installedApp.IconSource, Aspect = Aspect.AspectFit }
                };
            }
            else
            {
                iconView = new Border
                {
                    WidthRequest = 42,
                    HeightRequest = 42,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 },
                    BackgroundColor = Color.FromArgb("#131720"),
                    Stroke = Color.FromArgb("#252C3D"),
                    StrokeThickness = 1,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = ex.ShortGlyph,
                        TextColor = Color.FromArgb("#F1F4F9"),
                        FontSize = 13,
                        FontAttributes = FontAttributes.Bold,
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center
                    }
                };
            }

            var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            textStack.Children.Add(new Label
            {
                Text = ex.DisplayName,
                FontSize = 15,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#F1F4F9")
            });

            var statusText = isInstalled
                ? (ex.IsMonitoringSupported ? loc["ExchangeInstalledBadge"] : $"{loc["ExchangeInstalledBadge"]} · {loc["ExchangeSoonBadge"]}")
                : loc["ExchangeNotInstalledHint"];

            textStack.Children.Add(new Label
            {
                Text = statusText,
                FontSize = 11,
                TextColor = Color.FromArgb(isInstalled ? "#36B389" : "#D4AF6A"),
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 2
            });

            View rightView;
            if (!ex.IsMonitoringSupported)
            {
                rightView = new Border
                {
                    StrokeShape = new RoundRectangle { CornerRadius = 20 },
                    BackgroundColor = Color.FromArgb("#131720"),
                    Stroke = Color.FromArgb("#252C3D"),
                    StrokeThickness = 1,
                    Padding = new Thickness(9, 4),
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = loc["ExchangeSoonBadge"],
                        FontSize = 10,
                        FontAttributes = FontAttributes.Bold,
                        TextColor = Color.FromArgb("#8E98AB")
                    }
                };
            }
            else if (isInstalled)
            {
                rightView = new Border
                {
                    WidthRequest = 22,
                    HeightRequest = 22,
                    StrokeShape = new RoundRectangle { CornerRadius = 11 },
                    BackgroundColor = isSelected ? Color.FromArgb("#5E8BFF") : Colors.Transparent,
                    Stroke = Color.FromArgb(isSelected ? "#5E8BFF" : "#343E54"),
                    StrokeThickness = 1.5,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = isSelected ? "✓" : string.Empty,
                        FontSize = 12,
                        FontAttributes = FontAttributes.Bold,
                        TextColor = Color.FromArgb("#F1F4F9"),
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center
                    }
                };
            }
            else
            {
                var useBtn = new Button
                {
                    Text = isSelected ? "✓" : loc["ExchangeUseAnywayBtn"],
                    HeightRequest = 32,
                    MinimumHeightRequest = 32,
                    Padding = new Thickness(12, 0),
                    CornerRadius = 16,
                    FontSize = 11,
                    FontAttributes = FontAttributes.Bold,
                    BackgroundColor = Color.FromArgb(isSelected ? "#1A243B" : "#131720"),
                    TextColor = Color.FromArgb(isSelected ? "#5E8BFF" : "#F1F4F9"),
                    BorderColor = Color.FromArgb(isSelected ? "#304778" : "#252C3D"),
                    BorderWidth = 1,
                    VerticalOptions = LayoutOptions.Center
                };
                useBtn.Clicked += async (_, _) =>
                {
                    TriggerHaptic();
                    _selectedExchange = ex.Exchange;
                    UpdateSelectedExchangeUi();
                    await CloseExchangeSheetAsync();
                };
                rightView = useBtn;
            }

            rowGrid.Add(iconView, 0, 0);
            rowGrid.Add(textStack, 1, 0);
            rowGrid.Add(rightView, 2, 0);

            var card = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 16 },
                BackgroundColor = Color.FromArgb(isSelected ? "#1A243B" : "#1B212E"),
                Stroke = Color.FromArgb(isSelected ? "#304778" : "#252C3D"),
                StrokeThickness = 1,
                Content = rowGrid
            };

            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                TriggerHaptic();
                await card.ScaleTo(0.98, 70, Easing.CubicOut);
                await card.ScaleTo(1.0, 90, Easing.CubicIn);

                if (!isInstalled)
                {
                    var config = _billingClient.LastAppConfig ?? await _billingClient.GetAppConfigAsync();
                    var refUrl = config?.GetExchangeReferralUrl(ex.Exchange);
                    if (!string.IsNullOrWhiteSpace(refUrl))
                    {
                        await OpenReferralLinkAsync(refUrl);
                        return;
                    }

                    // Если ссылки для этой биржи на сервере нет, но мониторинг поддерживается — просто выбираем её
                    if (!ex.IsMonitoringSupported)
                        return;
                }

                if (!ex.IsMonitoringSupported)
                    return;

                _selectedExchange = ex.Exchange;
                UpdateSelectedExchangeUi();
                await CloseExchangeSheetAsync();
            };
            card.GestureRecognizers.Add(tap);

            ExchangeSheetList.Children.Add(card);
        }
    }

    private void UpdateSelectedExchangeUi()
    {
        var loc = LocalizationManager.Instance;
        var ex = ExchangeCatalog.Get(_selectedExchange);
        var installedApp = ExchangeCatalog.FindInstalledApp(ex, _appsByPackage);
        bool isInstalled = installedApp is not null;

        SelectedExchangeNameLabel.Text = ex.DisplayName;

        if (isInstalled && installedApp!.HasIcon)
        {
            SelectedExchangeAppIcon.Source = installedApp.IconSource;
            SelectedExchangeAppIconWrap.IsVisible = true;
            SelectedExchangeFallbackBox.IsVisible = false;
        }
        else
        {
            SelectedExchangeAppIconWrap.IsVisible = false;
            SelectedExchangeFallbackBox.IsVisible = true;
            SelectedExchangeFallbackBox.BackgroundColor = Color.FromArgb("#1B212E");
            SelectedExchangeFallbackLabel.Text = ex.ShortGlyph;
            SelectedExchangeFallbackLabel.TextColor = Color.FromArgb("#F1F4F9");
        }

        if (isInstalled)
        {
            SelectedExchangeStatusLabel.Text = loc["ExchangeInstalledBadge"];
            SelectedExchangeStatusLabel.TextColor = Color.FromArgb("#36B389");
            SelectedExchangeBadge.BackgroundColor = Color.FromArgb("#112621");
            SelectedExchangeBadge.Stroke = Color.FromArgb("#1F4D40");
            SelectedExchangeBadgeLabel.Text = "LIVE";
            SelectedExchangeBadgeLabel.TextColor = Color.FromArgb("#36B389");
        }
        else
        {
            SelectedExchangeStatusLabel.Text = loc["ExchangeNotInstalledHint"];
            SelectedExchangeStatusLabel.TextColor = Color.FromArgb("#D4AF6A");
            SelectedExchangeBadge.BackgroundColor = Color.FromArgb("#241F16");
            SelectedExchangeBadge.Stroke = Color.FromArgb("#4A3E26");
            SelectedExchangeBadgeLabel.Text = "WEB";
            SelectedExchangeBadgeLabel.TextColor = Color.FromArgb("#D4AF6A");
        }
    }

    private static async Task OpenReferralLinkAsync(string url)
    {
        try
        {
            await Launcher.Default.OpenAsync(new Uri(url));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert RefLink] {ex.Message}");
        }
    }

    private void OnMarketSpotClicked(object? sender, EventArgs e)
    {
        if (_selectedCryptoType == CloudAlertType.Liquidation)
            return;

        TriggerHaptic();
        _selectedMarket = MarketType.Spot;
        RefreshMarketButtons();
    }

    private void OnMarketFuturesClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        _selectedMarket = MarketType.Futures;
        RefreshMarketButtons();
    }

    private void RefreshMarketButtons()
    {
        bool isLiquidation = _selectedCryptoType == CloudAlertType.Liquidation;
        if (isLiquidation)
            _selectedMarket = MarketType.Futures;

        MarketSpotBtn.IsEnabled = !isLiquidation;
        MarketSpotBtn.Opacity = isLiquidation ? 0.38 : 1.0;
        LiquidationFuturesHintLabel.IsVisible = isLiquidation;

        StyleChip(MarketSpotBtn, _selectedMarket == MarketType.Spot);
        StyleChip(MarketFuturesBtn, _selectedMarket == MarketType.Futures);
    }

    // ============================================================
    // ВЫБОР СТОРОНЫ (ЛОНГ/ШОРТ ИЛИ ПОКУПКА/ПРОДАЖА)
    // ============================================================
    private void OnSideAnyClicked(object? sender, EventArgs e) { TriggerHaptic(); _selectedSide = AlertSideFilter.Any; RefreshSideButtons(); }
    private void OnSideLongBuyClicked(object? sender, EventArgs e) { TriggerHaptic(); _selectedSide = AlertSideFilter.LongOrBuy; RefreshSideButtons(); }
    private void OnSideShortSellClicked(object? sender, EventArgs e) { TriggerHaptic(); _selectedSide = AlertSideFilter.ShortOrSell; RefreshSideButtons(); }

    private void RefreshSideButtons()
    {
        var loc = LocalizationManager.Instance;
        bool isLiq = _selectedCryptoType == CloudAlertType.Liquidation;

        SideAnyBtn.Text = loc["SideAny"];
        SideLongBuyBtn.Text = isLiq ? loc["SideLong"] : loc["SideBuy"];
        SideShortSellBtn.Text = isLiq ? loc["SideShort"] : loc["SideSell"];

        StyleChip(SideAnyBtn, _selectedSide == AlertSideFilter.Any);

        SideLongBuyBtn.BackgroundColor = _selectedSide == AlertSideFilter.LongOrBuy ? Color.FromArgb("#112621") : Color.FromArgb("#1B212E");
        SideLongBuyBtn.TextColor = _selectedSide == AlertSideFilter.LongOrBuy ? Color.FromArgb("#36B389") : Color.FromArgb("#8E98AB");
        SideLongBuyBtn.BorderColor = _selectedSide == AlertSideFilter.LongOrBuy ? Color.FromArgb("#1F4D40") : Color.FromArgb("#252C3D");
        SideLongBuyBtn.BorderWidth = 1;

        SideShortSellBtn.BackgroundColor = _selectedSide == AlertSideFilter.ShortOrSell ? Color.FromArgb("#2A1519") : Color.FromArgb("#1B212E");
        SideShortSellBtn.TextColor = _selectedSide == AlertSideFilter.ShortOrSell ? Color.FromArgb("#D9535B") : Color.FromArgb("#8E98AB");
        SideShortSellBtn.BorderColor = _selectedSide == AlertSideFilter.ShortOrSell ? Color.FromArgb("#57252B") : Color.FromArgb("#252C3D");
        SideShortSellBtn.BorderWidth = 1;
    }

    // ============================================================
    // BOTTOM SHEET: ВЫБОР ТИПА ТРИГГЕРА
    // ============================================================
    private async void OnOpenTriggerSheetTapped(object? sender, TappedEventArgs e)
    {
        if (_isOverlayAnimating) return;
        TriggerHaptic();

        RenderTriggerSheetItems();
        await OpenTriggerSheetAsync();
    }

    private async void OnCloseTriggerSheetTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await CloseTriggerSheetAsync();
    }

    private async Task OpenTriggerSheetAsync()
    {
        _isOverlayAnimating = true;
        TriggerSheetBackdrop.Opacity = 0;
        TriggerSheetPanel.TranslationY = 480;
        TriggerSheetOverlay.IsVisible = true;

        await Task.WhenAll(
            TriggerSheetBackdrop.FadeTo(1.0, 220, Easing.CubicOut),
            TriggerSheetPanel.TranslateTo(0, 0, 280, Easing.CubicOut));

        _isOverlayAnimating = false;
    }

    private async Task CloseTriggerSheetAsync()
    {
        if (_isOverlayAnimating || !TriggerSheetOverlay.IsVisible) return;
        _isOverlayAnimating = true;

        await Task.WhenAll(
            TriggerSheetBackdrop.FadeTo(0, 180, Easing.CubicIn),
            TriggerSheetPanel.TranslateTo(0, 480, 220, Easing.CubicIn));

        TriggerSheetOverlay.IsVisible = false;
        _isOverlayAnimating = false;
    }

    private void RenderTriggerSheetItems()
    {
        var loc = LocalizationManager.Instance;
        TriggerSheetList.Children.Clear();

        foreach (var opt in TriggerOptions)
        {
            bool isSelected = opt.Type == _selectedCryptoType;

            var rowGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(44),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 12,
                Padding = new Thickness(14, 12)
            };

            var iconBox = new Border
            {
                WidthRequest = 44,
                HeightRequest = 44,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                BackgroundColor = Color.FromArgb(opt.IconBgHex),
                Stroke = Color.FromArgb(opt.IconBorderHex),
                StrokeThickness = 1,
                Padding = 5,
                VerticalOptions = LayoutOptions.Center,
                Content = new Image
                {
                    Source = opt.IconFile,
                    Aspect = Aspect.AspectFit
                }
            };

            var textStack = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
            textStack.Children.Add(new Label
            {
                Text = loc[opt.TitleKey],
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#F1F4F9"),
                LineBreakMode = LineBreakMode.TailTruncation
            });
            textStack.Children.Add(new Label
            {
                Text = loc[opt.DescKey],
                FontSize = 11,
                TextColor = Color.FromArgb("#8E98AB"),
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 2
            });

            var badge = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 20 },
                BackgroundColor = Color.FromArgb(opt.IsPro ? "#241F16" : "#112621"),
                Stroke = Color.FromArgb(opt.IsPro ? "#4A3E26" : "#1F4D40"),
                StrokeThickness = 1,
                Padding = new Thickness(9, 3),
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = opt.IsPro ? "PRO" : "FREE",
                    FontSize = 10,
                    FontAttributes = FontAttributes.Bold,
                    CharacterSpacing = 0.5,
                    TextColor = Color.FromArgb(opt.IsPro ? "#D4AF6A" : "#36B389")
                }
            };

            var checkCircle = new Border
            {
                WidthRequest = 22,
                HeightRequest = 22,
                StrokeShape = new RoundRectangle { CornerRadius = 11 },
                BackgroundColor = isSelected ? Color.FromArgb("#5E8BFF") : Colors.Transparent,
                Stroke = Color.FromArgb(isSelected ? "#5E8BFF" : "#343E54"),
                StrokeThickness = 1.5,
                VerticalOptions = LayoutOptions.Center,
                Content = new Label
                {
                    Text = isSelected ? "✓" : string.Empty,
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Color.FromArgb("#F1F4F9"),
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center
                }
            };

            rowGrid.Add(iconBox, 0, 0);
            rowGrid.Add(textStack, 1, 0);
            rowGrid.Add(badge, 2, 0);
            rowGrid.Add(checkCircle, 3, 0);

            var card = new Border
            {
                StrokeShape = new RoundRectangle { CornerRadius = 16 },
                BackgroundColor = Color.FromArgb(isSelected ? "#1A243B" : "#1B212E"),
                Stroke = Color.FromArgb(isSelected ? "#304778" : "#252C3D"),
                StrokeThickness = 1,
                Content = rowGrid
            };

            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                TriggerHaptic();
                await card.ScaleTo(0.98, 70, Easing.CubicOut);
                await card.ScaleTo(1.0, 90, Easing.CubicIn);

                if (opt.IsPro && !AppSettings.IsPro)
                {
                    await CloseTriggerSheetAsync();
                    await Navigation.PushAsync(new ProPaywallPage(_billingClient, loc["ProRequiredMessage"]));
                    return;
                }

                _selectedCryptoType = opt.Type;
                UpdateCryptoDynamicFields();
                await CloseTriggerSheetAsync();
            };
            card.GestureRecognizers.Add(tap);

            TriggerSheetList.Children.Add(card);
        }
    }

    private void UpdateCryptoDynamicFields()
    {
        var loc = LocalizationManager.Instance;
        var meta = TriggerOptions.First(o => o.Type == _selectedCryptoType);

        SelectedTriggerIconBox.BackgroundColor = Color.FromArgb(meta.IconBgHex);
        SelectedTriggerIconBox.Stroke = Color.FromArgb(meta.IconBorderHex);
        SelectedTriggerIconImage.Source = meta.IconFile;
        SelectedTriggerTitleLabel.Text = loc[meta.TitleKey];
        SelectedTriggerDescLabel.Text = loc[meta.DescKey];

        SelectedTriggerBadge.BackgroundColor = Color.FromArgb(meta.IsPro ? "#241F16" : "#112621");
        SelectedTriggerBadge.Stroke = Color.FromArgb(meta.IsPro ? "#4A3E26" : "#1F4D40");
        SelectedTriggerBadgeLabel.Text = meta.IsPro ? "PRO" : "FREE";
        SelectedTriggerBadgeLabel.TextColor = Color.FromArgb(meta.IsPro ? "#D4AF6A" : "#36B389");

        bool isWhale = _selectedCryptoType == CloudAlertType.WhaleWalletMove;
        bool usesWindow = _selectedCryptoType is CloudAlertType.PumpDumpPercent or CloudAlertType.OrderBookVolumeSpike;
        bool usesSide = _selectedCryptoType is CloudAlertType.Liquidation or CloudAlertType.OrderBookWallUsd;
        bool isWall = _selectedCryptoType == CloudAlertType.OrderBookWallUsd;

        CryptoExchangeAndMarketGroup.IsVisible = !isWhale;
        CryptoSymbolGroup.IsVisible = !isWhale;
        CryptoWalletGroup.IsVisible = isWhale;
        CryptoWindowGroup.IsVisible = usesWindow;
        CryptoSideGroup.IsVisible = usesSide;
        CryptoWallPriceGroup.IsVisible = isWall;

        RefreshMarketButtons();
        RefreshSideButtons();
        UpdateCryptoTargetLabel();
    }

    private void UpdateCryptoTargetLabel()
    {
        var loc = LocalizationManager.Instance;
        var coin = NormalizeCoinTicker(CryptoCoinEntry.Text);

        (CryptoTargetLabel.Text, CryptoTargetEntry.Placeholder) = _selectedCryptoType switch
        {
            CloudAlertType.PriceAbove or CloudAlertType.PriceBelow => (loc["TargetPriceLabel"], "50000"),
            CloudAlertType.PumpDumpPercent or CloudAlertType.OrderBookVolumeSpike => (loc["TargetPercentLabel"], "5"),
            CloudAlertType.OrderBookWallUsd => (loc["TargetWallUsdLabel"], "500000"),
            CloudAlertType.Liquidation => (loc["TargetLiquidationUsdLabel"], "100000"),
            CloudAlertType.WhaleWalletMove => (string.Format(loc["TargetCoinAmountFormat"], coin), "10"),
            _ => (loc["TargetPriceLabel"], "50000")
        };
    }

    private void OnCryptoCoinTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_selectedCryptoType == CloudAlertType.WhaleWalletMove)
            UpdateCryptoTargetLabel();
    }

    private void OnCoinPresetClicked(object? sender, EventArgs e)
    {
        if (sender is Button btn)
        {
            TriggerHaptic();
            CryptoCoinEntry.Text = btn.Text;
        }
    }

    private void OnPresetBtcClicked(object? sender, EventArgs e) { TriggerHaptic(); CryptoSymbolEntry.Text = "BTCUSDT"; }
    private void OnPresetEthClicked(object? sender, EventArgs e) { TriggerHaptic(); CryptoSymbolEntry.Text = "ETHUSDT"; }
    private void OnPresetSolClicked(object? sender, EventArgs e) { TriggerHaptic(); CryptoSymbolEntry.Text = "SOLUSDT"; }

    private void OnWindow1Clicked(object? sender, EventArgs e) { TriggerHaptic(); _windowMinutes = 1; RefreshWindowButtons(); }
    private void OnWindow5Clicked(object? sender, EventArgs e) { TriggerHaptic(); _windowMinutes = 5; RefreshWindowButtons(); }
    private void OnWindow15Clicked(object? sender, EventArgs e) { TriggerHaptic(); _windowMinutes = 15; RefreshWindowButtons(); }

    private void RefreshWindowButtons()
    {
        StyleChip(Window1Btn, _windowMinutes == 1);
        StyleChip(Window5Btn, _windowMinutes == 5);
        StyleChip(Window15Btn, _windowMinutes == 15);
    }

    private void UpdateSelectedAppUi()
    {
        if (_selectedApp is null || _selectedApp.IsAnyApp)
        {
            SelectedAppLabel.Text = LocalizationManager.Instance["AnyAppLabel"];
            SelectedAppIcon.Source = null;
            SelectedAppIcon.IsVisible = false;
            AnyAppIconBox.IsVisible = true;
        }
        else
        {
            SelectedAppLabel.Text = _selectedApp.DisplayName;
            SelectedAppIcon.Source = _selectedApp.IconSource;
            SelectedAppIcon.IsVisible = _selectedApp.HasIcon;
            AnyAppIconBox.IsVisible = !_selectedApp.HasIcon;
        }
    }

    private async void OnSelectAppTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        var pickerPage = new AppPickerPage(_installedAppsService);
        await Navigation.PushModalAsync(pickerPage);

        var picked = await pickerPage.WaitForSelectionAsync();
        if (picked is not null)
        {
            _selectedApp = picked.IsAnyApp ? null : picked;
            UpdateSelectedAppUi();
        }
    }

    private void OnScheduleToggled(object? sender, ToggledEventArgs e)
    {
        TriggerHaptic();
        ScheduleTimesGrid.IsVisible = e.Value;
    }

    private void OnCooldown15Clicked(object? sender, EventArgs e) { TriggerHaptic(); _cooldownSeconds = 15; RefreshCooldownButtons(); }
    private void OnCooldown60Clicked(object? sender, EventArgs e) { TriggerHaptic(); _cooldownSeconds = 60; RefreshCooldownButtons(); }
    private void OnCooldown300Clicked(object? sender, EventArgs e) { TriggerHaptic(); _cooldownSeconds = 300; RefreshCooldownButtons(); }

    private void RefreshCooldownButtons()
    {
        StyleChip(Cooldown15Btn, _cooldownSeconds == 15);
        StyleChip(Cooldown60Btn, _cooldownSeconds == 60);
        StyleChip(Cooldown300Btn, _cooldownSeconds == 300);

        StyleCallChip(CallCooldown15Btn, _cooldownSeconds == 15);
        StyleCallChip(CallCooldown60Btn, _cooldownSeconds == 60);
        StyleCallChip(CallCooldown300Btn, _cooldownSeconds == 300);
    }

    private static void StyleChip(Button btn, bool active)
    {
        btn.BackgroundColor = active ? Color.FromArgb("#1A243B") : Color.FromArgb("#1B212E");
        btn.TextColor = active ? Color.FromArgb("#5E8BFF") : Color.FromArgb("#8E98AB");
        btn.BorderColor = active ? Color.FromArgb("#304778") : Color.FromArgb("#252C3D");
        btn.BorderWidth = 1;
    }

    // ============================================================
    // СОХРАНЕНИЕ ПРАВИЛ (УВЕДОМЛЕНИЯ / ЗВОНКИ / КРИПТО)
    // ============================================================
    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();

        var existingRules = await _ruleRepository.GetAllAsync();
        if (_editingRule is null && !PlanLimits.CanCreateNewRule(existingRules, AppSettings.IsPro))
        {
            var loc = LocalizationManager.Instance;
            if (AppSettings.IsPro)
                await DisplayAlert(loc["AppTitle"], loc["LimitProMaxReachedMsg"], "OK");
            else
                await Navigation.PushAsync(new ProPaywallPage(_billingClient, loc["LimitSlotsReachedMsg"]));
            return;
        }

        bool canBeEnabled = PlanLimits.CanEnableRule(existingRules, _editingRule?.Id, AppSettings.IsPro);
        if (_activeSource == RuleSourceType.CloudCrypto && !canBeEnabled)
        {
            await Navigation.PushAsync(new ProPaywallPage(_billingClient, LocalizationManager.Instance["LimitActiveReachedMsg"]));
            return;
        }

        switch (_activeSource)
        {
            case RuleSourceType.CloudCrypto:
                await SaveCloudCryptoRuleAsync();
                break;
            case RuleSourceType.IncomingCall:
                await SaveCallRuleAsync(canBeEnabled);
                break;
            default:
                await SaveNotificationRuleAsync(canBeEnabled);
                break;
        }
    }

    private async Task SaveCallRuleAsync(bool canBeEnabled)
    {
        var loc = LocalizationManager.Instance;

        if (!_callConfig.HasAnyChannel)
        {
            await DisplayAlert(loc["AppTitle"], loc["ErrorNoCallChannel"], "OK");
            return;
        }

        _callConfig.AutoStopOnCallEnd = true;

        var contactFilter = CallContactEntry.Text?.Trim() ?? string.Empty;
        var customName = CallNameEntry.Text?.Trim();
        var autoName = string.IsNullOrWhiteSpace(contactFilter)
            ? $"{loc["SourceCallTab"]}: {loc["CallAnyCallerChip"]}"
            : $"{loc["SourceCallTab"]}: {contactFilter}";

        var rule = _editingRule ?? new AlertRule();
        rule.Name = string.IsNullOrWhiteSpace(customName) ? autoName : customName;
        rule.SourceType = RuleSourceType.IncomingCall;
        rule.PackageName = string.Empty;
        rule.SenderFilter = contactFilter;
        rule.IncludeKeywords = string.Empty;
        rule.ExcludeKeywords = string.Empty;
        rule.CallConfigJson = _callConfig.ToJson();
        rule.UseSchedule = CallScheduleSwitch.IsToggled;
        rule.ScheduleStart = CallStartTimePicker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        rule.ScheduleEnd = CallEndTimePicker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        rule.CooldownSeconds = _cooldownSeconds;
        rule.IsEnabled = _editingRule is null ? canBeEnabled : (_editingRule.IsEnabled && canBeEnabled);

        await _ruleRepository.SaveAsync(rule);
        await Navigation.PopAsync();
    }

    private async Task SaveCloudCryptoRuleAsync()
    {
        var loc = LocalizationManager.Instance;
        var alertType = _selectedCryptoType;

        bool isProFeature = alertType is not (CloudAlertType.PriceAbove or CloudAlertType.PriceBelow);
        if (isProFeature && !AppSettings.IsPro)
        {
            await Navigation.PushAsync(new ProPaywallPage(_billingClient, loc["ProRequiredMessage"]));
            return;
        }

        var isWhale = alertType == CloudAlertType.WhaleWalletMove;
        var symbol = isWhale
            ? NormalizeCoinTicker(CryptoCoinEntry.Text)
            : NormalizeTradingPair(CryptoSymbolEntry.Text);

        var wallet = (CryptoWalletEntry.Text ?? string.Empty).Trim();
        var rawTarget = (CryptoTargetEntry.Text ?? string.Empty).Trim().Replace(',', '.');

        if (!decimal.TryParse(rawTarget, NumberStyles.Any, CultureInfo.InvariantCulture, out var targetValue) ||
            targetValue <= 0 ||
            (isWhale ? string.IsNullOrWhiteSpace(wallet) : string.IsNullOrWhiteSpace(symbol)))
        {
            await DisplayAlert(loc["AppTitle"], loc["ErrorInvalidCryptoRule"], "OK");
            return;
        }

        decimal targetPrice = 0;
        if (alertType == CloudAlertType.OrderBookWallUsd)
        {
            var rawPrice = (CryptoWallPriceEntry.Text ?? string.Empty).Trim().Replace(',', '.');
            if (!string.IsNullOrEmpty(rawPrice))
            {
                if (!decimal.TryParse(rawPrice, NumberStyles.Any, CultureInfo.InvariantCulture, out targetPrice) || targetPrice <= 0)
                {
                    await DisplayAlert(loc["AppTitle"], loc["ErrorInvalidCryptoRule"], "OK");
                    return;
                }
            }
        }

        var effectiveMarket = alertType == CloudAlertType.Liquidation ? MarketType.Futures : _selectedMarket;
        var effectiveSide = alertType is CloudAlertType.Liquidation or CloudAlertType.OrderBookWallUsd
            ? _selectedSide
            : AlertSideFilter.Any;

        var marketShort = effectiveMarket == MarketType.Futures ? "FUT" : "SPOT";
        var sideTagLiq = effectiveSide switch
        {
            AlertSideFilter.LongOrBuy => "LONG",
            AlertSideFilter.ShortOrSell => "SHORT",
            _ => "ANY"
        };
        var sideTagWall = effectiveSide switch
        {
            AlertSideFilter.LongOrBuy => "BUY Wall",
            AlertSideFilter.ShortOrSell => "SELL Wall",
            _ => "Wall"
        };
        var priceSuffix = targetPrice > 0 ? $" @ ${targetPrice:N2}" : string.Empty;

        var customName = CryptoNameEntry.Text?.Trim();
        var autoName = alertType switch
        {
            CloudAlertType.PriceAbove => $"{_selectedExchange} {marketShort}: {symbol} ≥ ${targetValue:N2}",
            CloudAlertType.PriceBelow => $"{_selectedExchange} {marketShort}: {symbol} ≤ ${targetValue:N2}",
            CloudAlertType.PumpDumpPercent => $"{_selectedExchange} {marketShort}: {symbol} ±{targetValue}% ({_windowMinutes}m)",
            CloudAlertType.Liquidation => $"{_selectedExchange} FUT: {symbol} LIQ {sideTagLiq} ≥ ${targetValue:N0}",
            CloudAlertType.OrderBookWallUsd => $"{_selectedExchange} {marketShort}: {symbol} {sideTagWall} ≥ ${targetValue:N0}{priceSuffix}",
            CloudAlertType.OrderBookVolumeSpike => $"{_selectedExchange} {marketShort}: {symbol} Depth +{targetValue}%",
            CloudAlertType.WhaleWalletMove => $"Whale {symbol} ≥ {targetValue} {symbol}",
            _ => symbol
        };

        var rule = _editingRule ?? new AlertRule();
        var oldCfg = CloudRuleConfig.FromJson(rule.CloudConfigJson);

        rule.Name = string.IsNullOrWhiteSpace(customName) ? autoName : customName;
        rule.SourceType = RuleSourceType.CloudCrypto;
        rule.CooldownSeconds = _cooldownSeconds;
        rule.IsEnabled = true;

        var newCfg = new CloudRuleConfig
        {
            Exchange = _selectedExchange,
            Market = effectiveMarket,
            SideFilter = effectiveSide,
            AlertType = alertType,
            Symbol = symbol,
            TargetValue = targetValue,
            TargetPrice = targetPrice,
            WindowMinutes = _windowMinutes,
            WalletAddress = isWhale ? wallet : string.Empty
        };

        if (oldCfg?.ServerRuleId is int oldServerId)
            await _cloudClient.DeleteRuleAsync(oldServerId);

        var (serverRuleId, error) = await _cloudClient.CreateRuleAsync(rule, newCfg);
        if (serverRuleId is null)
        {
            await DisplayAlert(loc["AppTitle"], $"{loc["ErrorCloudSync"]}\n\n{error}", "OK");
            return;
        }

        newCfg.ServerRuleId = serverRuleId;
        rule.CloudConfigJson = newCfg.ToJson();

        await _ruleRepository.SaveAsync(rule);
        await Navigation.PopAsync();
    }

    private static string NormalizeTradingPair(string? raw)
    {
        var s = (raw ?? string.Empty).Trim().Replace("/", "").Replace("-", "").Replace(" ", "").ToUpperInvariant();
        if (string.IsNullOrEmpty(s))
            return string.Empty;

        if (!s.EndsWith("USDT", StringComparison.Ordinal) &&
            !s.EndsWith("USDC", StringComparison.Ordinal) &&
            !s.EndsWith("FDUSD", StringComparison.Ordinal) &&
            !s.EndsWith("BTC", StringComparison.Ordinal) &&
            !s.EndsWith("ETH", StringComparison.Ordinal))
        {
            s += "USDT";
        }

        return s;
    }

    private static string NormalizeCoinTicker(string? raw)
    {
        var s = (raw ?? "BTC").Trim().Replace("/", "").Replace(" ", "").ToUpperInvariant();
        return string.IsNullOrWhiteSpace(s) ? "BTC" : s;
    }

    private async Task SaveNotificationRuleAsync(bool canBeEnabled)
    {
        var loc = LocalizationManager.Instance;

        var packageName = _selectedApp?.PackageName ?? string.Empty;
        var senderFilter = SenderEntry.Text?.Trim() ?? string.Empty;
        var keywords = KeywordsEntry.Text?.Trim() ?? string.Empty;
        var excludes = ExcludeEntry.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(packageName) &&
            string.IsNullOrWhiteSpace(senderFilter) &&
            string.IsNullOrWhiteSpace(keywords))
        {
            await DisplayAlert(loc["AppTitle"], loc["ErrorEmptyRule"], "OK");
            return;
        }

        var customName = NameEntry.Text?.Trim();
        var appName = _selectedApp?.DisplayName ?? loc["AnyAppLabel"];
        var autoName = !string.IsNullOrWhiteSpace(keywords)
            ? $"{appName}: {keywords}"
            : !string.IsNullOrWhiteSpace(senderFilter)
                ? $"{appName} ({senderFilter})"
                : appName;

        var rule = _editingRule ?? new AlertRule();
        rule.Name = string.IsNullOrWhiteSpace(customName) ? autoName : customName;
        rule.SourceType = RuleSourceType.Notification;
        rule.PackageName = packageName;
        rule.SenderFilter = senderFilter;
        rule.IncludeKeywords = keywords;
        rule.ExcludeKeywords = excludes;
        rule.UseSchedule = ScheduleSwitch.IsToggled;
        rule.ScheduleStart = StartTimePicker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        rule.ScheduleEnd = EndTimePicker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        rule.CooldownSeconds = _cooldownSeconds;
        rule.IsEnabled = _editingRule is null ? canBeEnabled : (_editingRule.IsEnabled && canBeEnabled);

        await _ruleRepository.SaveAsync(rule);
        await Navigation.PopAsync();
    }

    private async void OnDeleteTapped(object? sender, TappedEventArgs e)
    {
        if (_editingRule is null)
            return;

        TriggerHaptic();
        var loc = LocalizationManager.Instance;
        bool confirm = await DisplayAlert(
            _editingRule.Name,
            loc["DeleteRuleConfirm"],
            loc["YesDelete"],
            loc["CancelButton"]);

        if (!confirm)
            return;

        if (_editingRule.SourceType == RuleSourceType.CloudCrypto)
        {
            var cfg = CloudRuleConfig.FromJson(_editingRule.CloudConfigJson);
            if (cfg?.ServerRuleId is int serverId)
                await _cloudClient.DeleteRuleAsync(serverId);
        }

        await _ruleRepository.DeleteAsync(_editingRule);
        await Navigation.PopAsync();
    }

    private async void OnBackTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        await Navigation.PopAsync();
    }

    private static void TriggerHaptic()
    {
        if (HapticFeedback.Default.IsSupported)
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }
}