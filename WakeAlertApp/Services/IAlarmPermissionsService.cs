using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace WakeAlertApp.Services;

public interface IAlarmPermissionsService
{
    bool HasNotificationPermission();
    Task<bool> RequestNotificationPermissionAsync();

    bool CanUseFullScreenIntent();
    void OpenFullScreenIntentSettings();

    bool HasNotificationListenerAccess();
    void OpenNotificationListenerSettings();
}
