using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public sealed class OfflineCheckPage : ContentPage
{
    private readonly IBillingClient _billingClient;
    private readonly Action _onDismissed;
    private readonly Button _retryBtn;
    private readonly Label _errorLabel;
    private bool _isBusy;

    public OfflineCheckPage(IBillingClient billingClient, Action onDismissed)
    {
        _billingClient = billingClient;
        _onDismissed = onDismissed;

        Shell.SetNavBarIsVisible(this, false);
        BackgroundColor = Color.FromArgb("#0B0E14");

        var loc = LocalizationManager.Instance;

        _errorLabel = new Label
        {
            Text = string.Empty,
            IsVisible = false,
            FontSize = 12,
            TextColor = Color.FromArgb("#F87171"),
            HorizontalTextAlignment = TextAlignment.Center
        };

        _retryBtn = new Button
        {
            Text = loc["OfflineCheckRetryBtn"],
            HeightRequest = 52,
            CornerRadius = 15,
            BackgroundColor = Color.FromArgb("#3B82F6"),
            TextColor = Colors.White,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 6, 0, 0)
        };
        _retryBtn.Clicked += OnRetryClicked;

        Content = new Grid
        {
            Padding = new Thickness(24),
            Children =
            {
                new Border
                {
                    VerticalOptions = LayoutOptions.Center,
                    StrokeShape = new RoundRectangle { CornerRadius = 22 },
                    BackgroundColor = Color.FromArgb("#131822"),
                    Stroke = Color.FromArgb("#242D3D"),
                    StrokeThickness = 1,
                    Padding = new Thickness(22, 26),
                    Content = new VerticalStackLayout
                    {
                        Spacing = 14,
                        Children =
                        {
                            new Label
                            {
                                Text = "📡",
                                FontSize = 36,
                                HorizontalTextAlignment = TextAlignment.Center
                            },
                            new Label
                            {
                                Text = loc["OfflineCheckTitle"],
                                FontSize = 20,
                                FontAttributes = FontAttributes.Bold,
                                TextColor = Color.FromArgb("#F8FAFC"),
                                HorizontalTextAlignment = TextAlignment.Center
                            },
                            new Label
                            {
                                Text = loc["OfflineCheckMessage"],
                                FontSize = 14,
                                TextColor = Color.FromArgb("#94A3B8"),
                                HorizontalTextAlignment = TextAlignment.Center,
                                LineHeight = 1.35
                            },
                            _errorLabel,
                            _retryBtn
                        }
                    }
                }
            }
        };
    }

    protected override bool OnBackButtonPressed() => true;

    private async void OnRetryClicked(object? sender, EventArgs e)
    {
        if (_isBusy)
            return;

        _isBusy = true;
        var loc = LocalizationManager.Instance;
        _retryBtn.IsEnabled = false;
        _retryBtn.Text = loc["OfflineCheckCheckingBtn"];
        _errorLabel.IsVisible = false;

        try
        {
            var config = await _billingClient.GetAppConfigAsync();
            var status = AppVersionGuard.EvaluateLocalStatus();

            if (status == VersionGuardStatus.Outdated)
            {
                await Navigation.PopModalAsync(animated: false);
                await Navigation.PushModalAsync(
                    new ForceUpdatePage(
                        AppInfo.Current.VersionString,
                        config?.MinAppVersion ?? AppVersionGuard.CachedMinVersion,
                        config?.UpdateUrl ?? AppVersionGuard.CachedUpdateUrl),
                    animated: false);
                return;
            }

            if (status == VersionGuardStatus.Ok)
            {
                _onDismissed();
                await Navigation.PopModalAsync(animated: false);
                return;
            }

            _errorLabel.Text = loc["OfflineCheckStillNoNet"];
            _errorLabel.IsVisible = true;
        }
        finally
        {
            _retryBtn.IsEnabled = true;
            _retryBtn.Text = loc["OfflineCheckRetryBtn"];
            _isBusy = false;
        }
    }
}