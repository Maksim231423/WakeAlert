using Microsoft.Maui.Controls.Shapes;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public sealed class ForceUpdatePage : ContentPage
{
    private readonly string? _updateUrl;

    public ForceUpdatePage(string currentVersion, string requiredVersion, string? updateUrl)
    {
        _updateUrl = updateUrl;
        Shell.SetNavBarIsVisible(this, false);
        BackgroundColor = Color.FromArgb("#0B0E14");

        var loc = LocalizationManager.Instance;

        var downloadBtn = new Button
        {
            Text = loc["ForceUpdateButton"],
            HeightRequest = 52,
            CornerRadius = 15,
            BackgroundColor = Color.FromArgb("#3B82F6"),
            TextColor = Colors.White,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(0, 8, 0, 0)
        };
        downloadBtn.Clicked += OnDownloadClicked;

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
                                Text = "⚠",
                                FontSize = 36,
                                TextColor = Color.FromArgb("#F59E0B"),
                                HorizontalTextAlignment = TextAlignment.Center
                            },
                            new Label
                            {
                                Text = loc["ForceUpdateTitle"],
                                FontSize = 21,
                                FontAttributes = FontAttributes.Bold,
                                TextColor = Color.FromArgb("#F8FAFC"),
                                HorizontalTextAlignment = TextAlignment.Center
                            },
                            new Label
                            {
                                Text = string.Format(loc["ForceUpdateMessage"], currentVersion, requiredVersion),
                                FontSize = 14,
                                TextColor = Color.FromArgb("#94A3B8"),
                                HorizontalTextAlignment = TextAlignment.Center,
                                LineHeight = 1.35
                            },
                            downloadBtn
                        }
                    }
                }
            }
        };
    }

    protected override bool OnBackButtonPressed() => true;

    private async void OnDownloadClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_updateUrl))
            return;

        try
        {
            await Launcher.Default.OpenAsync(new Uri(_updateUrl));
        }
        catch
        {
        }
    }
}