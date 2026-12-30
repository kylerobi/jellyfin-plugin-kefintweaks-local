using Jellyfin.Plugin.KefinTweaksLocal.Configuration;
using Jellyfin.Plugin.KefinTweaksLocal.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.KefinTweaksLocal;

/// <summary>
/// Downloads KefinTweaks releases, serves them from this Jellyfin server, and keeps them up to date.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuid = "28e941fd-d39c-4120-9611-0236a240e950";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    internal KefinTweaksSetup? Setup { get; set; }

    public override string Name => "KefinTweaks Local";

    public override string Description => "Self-hosts KefinTweaks on your Jellyfin server and installs new KefinTweaks releases automatically.";

    public override Guid Id => Guid.Parse(PluginGuid);

    /// <summary>Points KefinTweaks back at where it came from: the files on this server are gone after the uninstall.</summary>
    public override void OnUninstalling()
    {
        try
        {
            Setup?.Leave();
        }
        catch (Exception)
        {
            // Never in the way of the uninstall.
        }

        base.OnUninstalling();
    }

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "KefinTweaks Local",
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
                EnableInMainMenu = true,
                MenuIcon = "system_update"
            }
        };
    }
}
