using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public partial class UserAgreementPage : ContentPage
{
    private readonly bool _isReadOnly;
    private readonly Action? _onAccepted;

    public UserAgreementPage(bool isReadOnly = false, Action? onAccepted = null)
    {
        InitializeComponent();
        _isReadOnly = isReadOnly;
        _onAccepted = onAccepted;

        if (_isReadOnly)
        {
            BackHeaderButton.IsVisible = true;
            LangSwitchRow.IsVisible = false;
            SubtitleLabel.IsVisible = false;
            AcceptRow.IsVisible = false;
            ContinueButton.IsVisible = false;
            CloseButton.IsVisible = true;
        }
        else
        {
            UpdateContinueButtonStyle(isChecked: false);
            RefreshLanguageButtons();
        }
    }

    protected override bool OnBackButtonPressed()
    {
        // Блокируем кнопку «Назад», пока пользователь не принял соглашение
        if (!_isReadOnly)
            return true;

        return base.OnBackButtonPressed();
    }

    private void OnAcceptLabelTapped(object? sender, TappedEventArgs e)
    {
        AcceptCheckBox.IsChecked = !AcceptCheckBox.IsChecked;
    }

    private void OnAcceptCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        TriggerHaptic();
        UpdateContinueButtonStyle(e.Value);
    }

    private void UpdateContinueButtonStyle(bool isChecked)
    {
        ContinueButton.IsEnabled = isChecked;
        ContinueButton.BackgroundColor = isChecked
            ? Color.FromArgb("#3B82F6")
            : Color.FromArgb("#1E293B");
        ContinueButton.TextColor = isChecked
            ? Colors.White
            : Color.FromArgb("#64748B");
    }

    private void OnContinueClicked(object? sender, EventArgs e)
    {
        if (!AcceptCheckBox.IsChecked)
            return;

        TriggerHaptic();
        AppSettings.HasAcceptedTerms = true;
        _onAccepted?.Invoke();
    }

    private async void OnCloseClicked(object? sender, EventArgs e)
    {
        TriggerHaptic();
        await Navigation.PopAsync();
    }

    private void OnLangEnClicked(object? sender, EventArgs e) { TriggerHaptic(); LocalizationManager.Instance.SetLanguage("en"); RefreshLanguageButtons(); }
    private void OnLangRuClicked(object? sender, EventArgs e) { TriggerHaptic(); LocalizationManager.Instance.SetLanguage("ru"); RefreshLanguageButtons(); }
    private void OnLangUkClicked(object? sender, EventArgs e) { TriggerHaptic(); LocalizationManager.Instance.SetLanguage("uk"); RefreshLanguageButtons(); }

    private void RefreshLanguageButtons()
    {
        var current = LocalizationManager.Instance.CurrentLanguageCode;
        StyleLangButton(LangEnBtn, current == "en");
        StyleLangButton(LangRuBtn, current == "ru");
        StyleLangButton(LangUkBtn, current == "uk");
    }

    private static void StyleLangButton(Button btn, bool active)
    {
        btn.BackgroundColor = active ? Color.FromArgb("#3B82F6") : Color.FromArgb("#131822");
        btn.TextColor = active ? Colors.White : Color.FromArgb("#94A3B8");
        btn.BorderColor = active ? Color.FromArgb("#3B82F6") : Color.FromArgb("#242D3D");
        btn.BorderWidth = 1;
    }

    private static void TriggerHaptic()
    {
        if (HapticFeedback.Default.IsSupported)
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
    }
}