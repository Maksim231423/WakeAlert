using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace WakeAlertApp.Services;

public interface IPushTokenService
{
    Task SyncTokenWithServerAsync();
}
