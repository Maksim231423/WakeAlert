using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public interface ISirenService
{
    bool IsPlaying { get; }
    AlarmPayload? CurrentPayload { get; }

    event EventHandler<bool>? StateChanged;

    Task StartAsync(AlarmPayload payload);
    Task StopAsync();
}