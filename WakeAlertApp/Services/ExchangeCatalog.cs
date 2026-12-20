using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public sealed record ExchangeInfo(
    CryptoExchange Exchange,
    string DisplayName,
    string ShortGlyph,
    string AccentBgHex,
    string AccentFgHex,
    string[] PackageNames,
    bool IsMonitoringSupported,
    string ReferralUrl);

public static class ExchangeCatalog
{
    // TODO: Подставь сюда свои реферальные ссылки, когда зарегистрируешься в партнёрках бирж
    public static readonly IReadOnlyList<ExchangeInfo> All =
    [
        new(
            CryptoExchange.Binance,
            "Binance",
            "B",
            "#3B2F0B",
            "#F0B90B",
            ["com.binance.dev", "com.binance.us"],
            IsMonitoringSupported: true,
            ReferralUrl: "https://accounts.binance.com/register"),

        new(
            CryptoExchange.Bybit,
            "Bybit",
            "BY",
            "#2A2312",
            "#F7A600",
            ["com.bybit.app"],
            IsMonitoringSupported: true,
            ReferralUrl: "https://www.bybit.com/invite"),

        new(
            CryptoExchange.OKX,
            "OKX",
            "OK",
            "#1E293B",
            "#E2E8F0",
            ["com.okinc.okex.gp", "com.okinc.okex"],
            IsMonitoringSupported: false,
            ReferralUrl: "https://www.okx.com/join"),

        new(
            CryptoExchange.WhiteBIT,
            "WhiteBIT",
            "WB",
            "#2E2411",
            "#EAB308",
            ["com.whitebit.android"],
            IsMonitoringSupported: false,
            ReferralUrl: "https://whitebit.com/referral")
    ];

    public static ExchangeInfo Get(CryptoExchange exchange) =>
        All.First(e => e.Exchange == exchange);

    public static InstalledAppInfo? FindInstalledApp(
        ExchangeInfo exchange,
        IReadOnlyDictionary<string, InstalledAppInfo> appsByPackage)
    {
        foreach (var pkg in exchange.PackageNames)
        {
            if (appsByPackage.TryGetValue(pkg, out var app))
                return app;
        }
        return null;
    }

    public static bool HasAnyInstalledExchange(IReadOnlyDictionary<string, InstalledAppInfo> appsByPackage) =>
        All.Any(ex => FindInstalledApp(ex, appsByPackage) is not null);

    public static string? ResolveInstalledPackageName(CryptoExchange exchange, Func<string, bool> isPackageInstalled)
    {
        var info = Get(exchange);
        foreach (var pkg in info.PackageNames)
        {
            if (isPackageInstalled(pkg))
                return pkg;
        }
        return null;
    }
}