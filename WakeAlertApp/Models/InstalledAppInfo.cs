using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace WakeAlertApp.Models;

public sealed class InstalledAppInfo
{
    private ImageSource? _iconSource;

    public string DisplayName { get; init; } = string.Empty;
    public string PackageName { get; init; } = string.Empty;
    public byte[]? IconBytes { get; init; }

    public bool IsAnyApp => string.IsNullOrEmpty(PackageName);
    public bool HasIcon => IconBytes is { Length: > 0 };

    public ImageSource? IconSource =>
        _iconSource ??= HasIcon
            ? ImageSource.FromStream(() => new MemoryStream(IconBytes!))
            : null;
}
