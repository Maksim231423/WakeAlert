using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using WakeAlertApp.Models;
using AndroidApp = Android.App.Application;

namespace WakeAlertApp.Services;

public sealed class AndroidInstalledAppsService : IInstalledAppsService
{
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private IReadOnlyList<InstalledAppInfo>? _cachedApps;

    public async Task<IReadOnlyList<InstalledAppInfo>> GetInstalledAppsAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedApps is not null)
            return _cachedApps;

        await _loadLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _cachedApps is not null)
                return _cachedApps;

            _cachedApps = await Task.Run(LoadAppsFromPackageManager).ConfigureAwait(false);
            return _cachedApps;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static List<InstalledAppInfo> LoadAppsFromPackageManager()
    {
        var context = AndroidApp.Context;
        var pm = context.PackageManager;
        if (pm is null)
            return [];

        var mainIntent = new Intent(Intent.ActionMain, null);
        mainIntent.AddCategory(Intent.CategoryLauncher);

        IList<ResolveInfo> resolvedApps;
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            resolvedApps = pm.QueryIntentActivities(
                mainIntent,
                PackageManager.ResolveInfoFlags.Of(0));
        }
        else
        {
#pragma warning disable CA1422
            resolvedApps = pm.QueryIntentActivities(mainIntent, (PackageInfoFlags)0);
#pragma warning restore CA1422
        }

        var ownPackage = context.PackageName ?? string.Empty;
        var seenPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<InstalledAppInfo>();

        foreach (var info in resolvedApps)
        {
            var packageName = info.ActivityInfo?.PackageName;
            if (string.IsNullOrWhiteSpace(packageName))
                continue;

            // Исключаем себя и дубликаты (если у приложения несколько ярлыков)
            if (string.Equals(packageName, ownPackage, StringComparison.OrdinalIgnoreCase) ||
                !seenPackages.Add(packageName))
            {
                continue;
            }

            var label = info.LoadLabel(pm);
            if (string.IsNullOrWhiteSpace(label))
                label = packageName;

            var iconDrawable = info.LoadIcon(pm);
            var iconBytes = DrawableToPngBytes(iconDrawable, sizePx: 96);

            result.Add(new InstalledAppInfo
            {
                DisplayName = label,
                PackageName = packageName,
                IconBytes = iconBytes
            });
        }

        result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    private static byte[]? DrawableToPngBytes(Drawable? drawable, int sizePx)
    {
        if (drawable is null)
            return null;

        var config = Bitmap.Config.Argb8888;
        var format = Bitmap.CompressFormat.Png;
        if (config is null || format is null)
            return null;

        using var bitmap = Bitmap.CreateBitmap(sizePx, sizePx, config);
        if (bitmap is null)
            return null;

        using var canvas = new Canvas(bitmap);
        drawable.SetBounds(0, 0, canvas.Width, canvas.Height);
        drawable.Draw(canvas);

        using var stream = new MemoryStream();
        bitmap.Compress(format, 90, stream);
        return stream.ToArray();
    }
}