using WakeAlertApp.Services;
using System.Globalization;

namespace WakeAlertApp.Pages;

public partial class ProPaywallPage : ContentPage
{
    private readonly IBillingClient _billingClient;
    private string _selectedPlanId = "pro_1m";
    private long? _pendingInvoiceId;
    private bool _isBusy;

    public ProPaywallPage(IBillingClient billingClient, string? limitReasonMessage = null)
    {
        InitializeComponent();
        _billingClient = billingClient;

        if (!string.IsNullOrWhiteSpace(limitReasonMessage))
        {
            ReasonBanner.IsVisible = true;
            ReasonBannerLabel.Text = limitReasonMessage;
        }

        UpdatePlanSelectionUi();
        UpdateSubscriptionUi();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_pendingInvoiceId.HasValue)
        {
            await CheckPendingInvoiceAsync(silentIfUnpaid: true);
            return;
        }

        var status = await _billingClient.SyncStatusAsync();
        if (status is not null)
            TestnetNoticeLabel.IsVisible = status.IsTestnet;

        UpdateSubscriptionUi();
    }

    private void UpdateSubscriptionUi()
    {
        var loc = LocalizationManager.Instance;

        Plan1MPriceLabel.Text = $"${AppSettings.MonthPriceUsd}";
        Plan3MPriceLabel.Text = $"${AppSettings.QuarterPriceUsd}";
        UpdateDiscountBadge();

        bool isPro = AppSettings.IsPro;
        ActiveProCard.IsVisible = isPro;

        if (isPro)
        {
            var until = AppSettings.ProExpiresAtUtc?.ToLocalTime() ?? DateTime.Now.AddDays(30);
            ActiveProUntilLabel.Text = string.Format(loc["PlanProActiveUntilFormat"], until);
            RecoveryKeyValueLabel.Text = string.IsNullOrWhiteSpace(AppSettings.RecoveryKey)
                ? "—"
                : AppSettings.RecoveryKey;
        }
    }

    private void UpdateDiscountBadge()
    {
        var monthRaw = (AppSettings.MonthPriceUsd ?? string.Empty).Trim().Replace(',', '.');
        var quarterRaw = (AppSettings.QuarterPriceUsd ?? string.Empty).Trim().Replace(',', '.');

        if (!decimal.TryParse(monthRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out var monthPrice) ||
            !decimal.TryParse(quarterRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out var quarterPrice) ||
            monthPrice <= 0m || quarterPrice <= 0m)
        {
            Plan3MDiscountBadge.IsVisible = false;
            return;
        }

        var fullThreeMonths = monthPrice * 3m;
        if (quarterPrice >= fullThreeMonths)
        {
            Plan3MDiscountBadge.IsVisible = false;
            return;
        }

        int discountPercent = (int)Math.Round(
            (1m - (quarterPrice / fullThreeMonths)) * 100m,
            MidpointRounding.AwayFromZero);

        if (discountPercent <= 0)
        {
            Plan3MDiscountBadge.IsVisible = false;
            return;
        }

        Plan3MDiscountLabel.Text = LocalizationManager.Instance.CurrentLanguageCode switch
        {
            "ru" => $"ÂÛÃÎÄÀ {discountPercent}%",
            "uk" => $"ÂÈÃÎÄÀ {discountPercent}%",
            _ => $"SAVE {discountPercent}%"
        };
        Plan3MDiscountBadge.IsVisible = true;
    }

    private void UpdatePlanSelectionUi()
    {
        bool is1M = _selectedPlanId == "pro_1m";

        Plan1MCard.BackgroundColor = Color.FromArgb(is1M ? "#241F16" : "#131720");
        Plan1MCard.Stroke = Color.FromArgb(is1M ? "#D4AF6A" : "#252C3D");
        Plan1MCard.StrokeThickness = is1M ? 1.5 : 1;

        Plan3MCard.BackgroundColor = Color.FromArgb(!is1M ? "#241F16" : "#131720");
        Plan3MCard.Stroke = Color.FromArgb(!is1M ? "#D4AF6A" : "#252C3D");
        Plan3MCard.StrokeThickness = !is1M ? 1.5 : 1;
    }

    private void OnSelectPlan1MTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        _selectedPlanId = "pro_1m";
        UpdatePlanSelectionUi();
    }

    private void OnSelectPlan3MTapped(object? sender, TappedEventArgs e)
    {
        TriggerHaptic();
        _selectedPlanId = "pro_3m";
        UpdatePlanSelectionUi();
    }

    private async void OnPayWithCryptoClicked(object? sender, EventArgs e)
    {
        if (_isBusy) return;
        TriggerHaptic();
        _isBusy = true;
        PayCryptoButton.IsEnabled = false;

        try
        {
            var (invoice, error) = await _billingClient.CreateInvoiceAsync(_selectedPlanId);
            if (invoice is null || string.IsNullOrWhiteSpace(invoice.PayUrl))
            {
                await DisplayAlert(LocalizationManager.Instance["AppTitle"], error ?? "Failed to create invoice", "OK");
                return;
            }

            _pendingInvoiceId = invoice.InvoiceId;
            PendingPaymentBox.IsVisible = true;
            TestnetNoticeLabel.IsVisible = invoice.IsTestnet;

            await Launcher.Default.OpenAsync(new Uri(invoice.PayUrl));
        }
        catch (Exception ex)
        {
            await DisplayAlert(LocalizationManager.Instance["AppTitle"], ex.Message, "OK");
        }
        finally
        {
            PayCryptoButton.IsEnabled = true;
            _isBusy = false;
        }
    }

    private async void OnCheckPaymentClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await CheckPendingInvoiceAsync(silentIfUnpaid: false);
    }

    private async Task CheckPendingInvoiceAsync(bool silentIfUnpaid)
    {
        if (_isBusy || !_pendingInvoiceId.HasValue) return;
        _isBusy = true;
        CheckPaymentButton.IsEnabled = false;

        try
        {
            var loc = LocalizationManager.Instance;
            var (result, error) = await _billingClient.CheckInvoiceAsync(_pendingInvoiceId.Value);

            if (result is null)
            {
                if (!silentIfUnpaid)
                    await DisplayAlert(loc["AppTitle"], error ?? "Check failed", "OK");
                return;
            }

            if (result.IsPro)
            {
                _pendingInvoiceId = null;
                PendingPaymentBox.IsVisible = false;
                ReasonBanner.IsVisible = false;
                UpdateSubscriptionUi();
                await DisplayAlert(loc["PlanProName"], loc["PaymentConfirmedMsg"], "OK");
                return;
            }

            if (string.Equals(result.Status, "expired", StringComparison.OrdinalIgnoreCase))
            {
                _pendingInvoiceId = null;
                PendingPaymentBox.IsVisible = false;
            }

            if (!silentIfUnpaid)
                await DisplayAlert(loc["AppTitle"], $"Status: {result.Status}", "OK");
        }
        finally
        {
            CheckPaymentButton.IsEnabled = true;
            _isBusy = false;
        }
    }

    private async void OnCopyKeyClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(AppSettings.RecoveryKey))
            return;

        TriggerHaptic();
        await Clipboard.Default.SetTextAsync(AppSettings.RecoveryKey);

        var loc = LocalizationManager.Instance;
        CopyKeyBtn.Text = loc["CopiedToast"];
        CopyKeyBtn.BackgroundColor = Color.FromArgb("#112621");
        CopyKeyBtn.BorderColor = Color.FromArgb("#1F4D40");
        CopyKeyBtn.TextColor = Color.FromArgb("#36B389");
        await Task.Delay(1500);
        CopyKeyBtn.Text = loc["CopyKeyBtn"];
        CopyKeyBtn.BackgroundColor = Color.FromArgb("#1B212E");
        CopyKeyBtn.BorderColor = Color.FromArgb("#4A3E26");
        CopyKeyBtn.TextColor = Color.FromArgb("#D4AF6A");
    }

    private async void OnRestoreKeyClicked(object? sender, EventArgs e)
    {
        if (_isBusy) return;
        var key = RestoreKeyEntry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key))
            return;

        TriggerHaptic();
        _isBusy = true;
        RestoreKeyButton.IsEnabled = false;

        try
        {
            var loc = LocalizationManager.Instance;
            var (status, error) = await _billingClient.RestoreByKeyAsync(key);
            if (status is null || !status.IsPro)
            {
                await DisplayAlert(loc["AppTitle"], error ?? "Restore failed", "OK");
                return;
            }

            RestoreKeyEntry.Text = string.Empty;
            ReasonBanner.IsVisible = false;
            UpdateSubscriptionUi();
            await DisplayAlert(loc["PlanProName"], loc["RestoreSuccessMsg"], "OK");
        }
        finally
        {
            RestoreKeyButton.IsEnabled = true;
            _isBusy = false;
        }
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