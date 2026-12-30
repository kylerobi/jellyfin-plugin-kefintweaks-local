using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.KefinTweaksLocal.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether KefinTweaks is added, or switched from jsDelivr to this server, by itself.
    /// </summary>
    public bool SetUpAutomatically { get; set; } = true;

    /// <summary>
    /// Gets or sets the address KefinTweaks loaded from before it was switched to this server. Filled in by the plugin.
    /// </summary>
    public string PreviousSource { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether KefinTweaks has been on this server, so it isn't added again after someone
    /// removed it. Filled in by the plugin.
    /// </summary>
    public bool KefinTweaksSeen { get; set; }

    /// <summary>
    /// Gets or sets the GitHub repository KefinTweaks is downloaded from, as owner/name.
    /// </summary>
    public string Repository { get; set; } = "ranaldsgift/KefinTweaks";

    /// <summary>
    /// Gets or sets a value indicating whether the scheduled task installs new releases by itself.
    /// When off, the task only records that an update is available.
    /// </summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether GitHub pre-releases count as updates.
    /// </summary>
    public bool IncludePrereleases { get; set; }

    /// <summary>
    /// Gets or sets a release tag (e.g. v0.5.3) to stay on. Blank = follow the newest release.
    /// While set, automatic updates are paused.
    /// </summary>
    public string PinnedVersion { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how long browsers may reuse a file before asking the server again, in minutes.
    /// 0 = always ask (a quick "not modified" reply), so a new version is picked up on the next page load.
    /// </summary>
    public int BrowserCacheMinutes { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether KefinTweaks' menu links, home screen sections and other private settings are
    /// kept out of JavaScript Injector's public script and only given to signed-in users.
    /// </summary>
    public bool HideSettingsUntilSignIn { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the home sections are drawn with the items the browser kept from last time,
    /// instead of as empty placeholders that fill one by one.
    /// </summary>
    public bool ShowHomeSectionsTogether { get; set; } = true;
}
