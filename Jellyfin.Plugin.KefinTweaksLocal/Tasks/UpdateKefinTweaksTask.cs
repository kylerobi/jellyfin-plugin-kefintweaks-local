using Jellyfin.Plugin.KefinTweaksLocal.Services;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.KefinTweaksLocal.Tasks;

/// <summary>
/// Dashboard → Scheduled Tasks → "Update KefinTweaks". Runs at startup and every 6 hours by default.
/// Installs the first copy if none is installed yet, then installs new releases when automatic updates are on.
/// </summary>
public class UpdateKefinTweaksTask : IScheduledTask
{
    private readonly KefinTweaksStore _store;

    private readonly KefinTweaksSetup _setup;

    public UpdateKefinTweaksTask(KefinTweaksStore store, KefinTweaksSetup setup)
    {
        _store = store;
        _setup = setup;
    }

    public string Name => "Update KefinTweaks";

    public string Key => "KefinTweaksLocalUpdate";

    public string Description => "Checks GitHub for a new KefinTweaks release and installs it on this server.";

    public string Category => "KefinTweaks";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance!.Configuration;
        // Always install when nothing is installed yet, so a fresh setup works without pressing anything.
        var install = config.AutoUpdate || _store.CurrentDirectory is null || !string.IsNullOrWhiteSpace(config.PinnedVersion);
        try
        {
            await _store.CheckAsync(install, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Also when GitHub can't be reached: the files may be here already.
            _setup.Automatic();
        }

        progress.Report(100);
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return new[]
        {
            new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger },
            new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(6).Ticks }
        };
    }
}
