using WakeAlertApp.Models;
using WakeAlertApp.Services;

namespace WakeAlertApp.Pages;

public partial class AppPickerPage : ContentPage
{
    private readonly IInstalledAppsService _appsService;
    private readonly TaskCompletionSource<InstalledAppInfo?> _selectionTcs = new();
    private List<InstalledAppInfo> _allItems = [];

    public AppPickerPage(IInstalledAppsService appsService)
    {
        InitializeComponent();
        _appsService = appsService;
    }

    public Task<InstalledAppInfo?> WaitForSelectionAsync() => _selectionTcs.Task;

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_allItems.Count > 0)
            return;

        var installed = await _appsService.GetInstalledAppsAsync();

        var anyApp = new InstalledAppInfo
        {
            DisplayName = LocalizationManager.Instance["AnyAppLabel"],
            PackageName = string.Empty
        };

        _allItems = [anyApp, .. installed];

        AppsCollectionView.ItemsSource = _allItems;
        LoadingContainer.IsVisible = false;
        AppsCollectionView.IsVisible = true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _selectionTcs.TrySetResult(null);
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        var query = e.NewTextValue?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            AppsCollectionView.ItemsSource = _allItems;
            return;
        }

        AppsCollectionView.ItemsSource = _allItems
            .Where(a =>
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.PackageName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private async void OnAppSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not InstalledAppInfo selected)
            return;

        AppsCollectionView.SelectedItem = null;
        _selectionTcs.TrySetResult(selected);
        await Navigation.PopModalAsync();
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        _selectionTcs.TrySetResult(null);
        await Navigation.PopModalAsync();
    }
}