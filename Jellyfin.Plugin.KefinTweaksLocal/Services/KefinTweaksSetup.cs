using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.KefinTweaksLocal.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KefinTweaksLocal.Services;

/// <summary>
/// Points KefinTweaks at the files on this server, by changing two addresses in the JavaScript Injector plugin's settings: the
/// one in the script that loads KefinTweaks, and the one in KefinTweaks' own settings. Everything else in there stays as it is.
/// KefinTweaks' third entry ("KefinTweaks-injector") reads the address from those settings, so it needs no change.
/// </summary>
public partial class KefinTweaksSetup : IHostedService
{
    private const string LoaderName = "KefinTweaks";
    private const string InjectorName = "KefinTweaks-injector";
    private const string FilesPath = "/KefinTweaksLocal/files/";
    private const string RootKey = "kefinTweaksRoot";
    private const string ResolvedKey = "kefinTweaksRootResolved";

    private readonly IPluginManager _plugins;
    private readonly IServerConfigurationManager _serverConfig;
    private readonly KefinTweaksStore _store;
    private readonly ILogger<KefinTweaksSetup> _logger;
    private readonly object _gate = new();

    public KefinTweaksSetup(IPluginManager plugins, IServerConfigurationManager serverConfig, KefinTweaksStore store, ILogger<KefinTweaksSetup> logger)
    {
        _plugins = plugins;
        _serverConfig = serverConfig;
        _store = store;
        _logger = logger;
    }

    /// <summary>What an address points at.</summary>
    private enum Source
    {
        None,
        Local,

        /// <summary>jsDelivr, following the newest release.</summary>
        Latest,

        /// <summary>jsDelivr, on a version or branch someone chose.</summary>
        Chosen,
        Other
    }

    /// <summary>
    /// Gets where KefinTweaks' files are on this server. Without the host name, so it works on every address people use.
    /// </summary>
    public string LocalRoot => BaseUrl(_serverConfig) + FilesPath;

    /// <summary>Jellyfin's base URL: empty, or starting with a slash and not ending in one.</summary>
    internal static string BaseUrl(IServerConfigurationManager serverConfig)
    {
        var b = (((NetworkConfiguration)serverConfig.GetConfiguration("network")).BaseUrl ?? string.Empty).Trim().TrimEnd('/');
        return b.Length == 0 || b.StartsWith('/') ? b : "/" + b;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.Setup = this;
            plugin.ConfigurationChanged += (_, _) => Automatic();
        }

        Automatic();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>How KefinTweaks is set up right now.</summary>
    public SetupStatus Status()
    {
        lock (_gate)
        {
            return Describe(Look());
        }
    }

    /// <summary>
    /// Adds KefinTweaks, or switches it from jsDelivr to this server, when that setting is on. Leaves it alone when someone chose
    /// a version, a branch or another place to load it from, turned it off, or removed it.
    /// </summary>
    public void Automatic()
    {
        // Never before the files are here: KefinTweaks would stop working.
        if (Plugin.Instance is not { } plugin || !plugin.Configuration.SetUpAutomatically || _store.CurrentDirectory is null)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                var now = Look();
                // KefinTweaks' own settings decide. Until its installer has been completed, the script that loads it does.
                var source = now.Root == Source.None ? now.Script : now.Root;
                var usable = now.Config is not null && (now.Settings is null || (now.SettingsOn && now.Readable));
                var missing = now.Config is not null && Describe(now).State == "notAdded";
                if (missing ? !plugin.Configuration.KefinTweaksSeen : usable && (source == Source.Latest || source == Source.Local))
                {
                    Connect(now, force: false);
                }

                // Once it has been there, someone who removes it doesn't get it back.
                if (now.Config is not null && !plugin.Configuration.KefinTweaksSeen)
                {
                    plugin.Configuration.KefinTweaksSeen = true;
                    plugin.SaveConfiguration();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't point KefinTweaks at this server");
        }
    }

    /// <summary>Points KefinTweaks at this server wherever it loads from now, and adds it if it isn't there yet.</summary>
    public SetupStatus Use()
    {
        lock (_gate)
        {
            var now = Look();
            if (now.Config is null)
            {
                throw new InvalidOperationException("The JavaScript Injector plugin isn't running. Install it, restart Jellyfin and try again.");
            }

            if (_store.CurrentDirectory is null)
            {
                throw new InvalidOperationException("KefinTweaks isn't downloaded yet.");
            }

            if (Describe(now).State == "unreadable")
            {
                throw new InvalidOperationException("The KefinTweaks scripts in JavaScript Injector were edited by hand, so they can't be changed from here. Follow the steps under Set up by hand.");
            }

            Connect(now, force: true);
            return Describe(Look());
        }
    }

    /// <summary>Points KefinTweaks back at jsDelivr, or at the address it used before.</summary>
    public SetupStatus Leave()
    {
        lock (_gate)
        {
            var now = Look();
            if (now.Config is not null)
            {
                var before = Plugin.Instance?.Configuration.PreviousSource ?? string.Empty;
                var latest = $"https://cdn.jsdelivr.net/gh/{Repository}@latest/";
                var root = Kind(before) is Source.None or Source.Local ? latest : before;
                var changed = false;
                if (now.Script == Source.Local)
                {
                    changed |= SetScript(now.Loader!, (Kind(root) == Source.Other ? root : latest) + KefinTweaksStore.EntryScript);
                }

                if (now.Root == Source.Local)
                {
                    changed |= SetRoot(now.Settings!, root);
                }

                if (changed)
                {
                    Save(now);
                    _logger.LogInformation("KefinTweaks loads from {Source} again", root);
                }
            }

            return Describe(Look());
        }
    }

    private static string Repository => Plugin.Instance?.Configuration.Repository?.Trim() is { Length: > 0 } r ? r : "ranaldsgift/KefinTweaks";

    private static string Text(object entry, string name) => entry.GetType().GetProperty(name)?.GetValue(entry) as string ?? string.Empty;

    private static bool On(object entry) => entry.GetType().GetProperty("Enabled")?.GetValue(entry) is not false;

    private static void Set(object entry, string name, object value) => entry.GetType().GetProperty(name)?.SetValue(entry, value);

    private void Connect(Found now, bool force)
    {
        var root = LocalRoot;
        var before = now.RootText;
        var changed = false;

        if (now.Loader is not null)
        {
            var here = Kind(now.ScriptText) == Source.Local;
            if ((!here && (force || now.Script is Source.Latest or Source.Chosen)) || IsOldBaseUrl(now.ScriptText, root))
            {
                changed |= SetScript(now.Loader, root + KefinTweaksStore.EntryScript);
            }

            changed |= force && TurnOn(now.Loader);
        }

        if (now.Settings is null)
        {
            changed |= Add(now, KefinTweaksSettings.EntryName, NewSettings(root));
            if (now.Loader is null)
            {
                changed |= Add(now, LoaderName, LoaderScript(root));
            }
        }
        else
        {
            if (now.Root != Source.Local || IsOldBaseUrl(now.RootText, root))
            {
                changed |= SetRoot(now.Settings, root);
            }

            changed |= force && TurnOn(now.Settings);
        }

        if (!changed)
        {
            return;
        }

        // To go back to it later. Not when only the base URL changed.
        if (Kind(before) is not (Source.None or Source.Local) && Plugin.Instance is { } plugin && plugin.Configuration.PreviousSource != before)
        {
            plugin.Configuration.PreviousSource = before;
            plugin.SaveConfiguration();
        }

        Save(now);
        _logger.LogInformation("KefinTweaks now loads from this server ({Root}) instead of {Before}", root, before.Length == 0 ? "nowhere" : before);
    }

    private static bool TurnOn(object entry)
    {
        if (On(entry))
        {
            return false;
        }

        Set(entry, "Enabled", true);
        return true;
    }

    private static void Save(Found now) => now.Plugin!.UpdateConfiguration(now.Plugin.Configuration);

    /// <summary>A path on this server that was right before the base URL was changed.</summary>
    private static bool IsOldBaseUrl(string address, string root) =>
        address.StartsWith('/') && Kind(address) == Source.Local && !address.StartsWith(root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds an entry to a changed copy of the list, as a page may be reading the current one.</summary>
    private static bool Add(Found now, string name, string script)
    {
        var property = now.Config!.GetType().GetProperty("CustomJavaScripts")!;
        var list = (IList)property.GetValue(now.Config)!;
        var copy = (IList)Activator.CreateInstance(list.GetType())!;
        var entry = Activator.CreateInstance(list.GetType().GetGenericArguments()[0])!;
        Set(entry, "Name", name);
        Set(entry, "Script", script);
        Set(entry, "Enabled", true);
        Set(entry, "RequiresAuthentication", false);

        // KefinTweaks-injector uses the settings, so they have to come first.
        var added = false;
        foreach (var item in list)
        {
            if (!added && Text(item, "Name") == InjectorName)
            {
                copy.Add(entry);
                added = true;
            }

            copy.Add(item);
        }

        if (!added)
        {
            copy.Add(entry);
        }

        property.SetValue(now.Config, copy);
        return true;
    }

    private static string LoaderScript(string root) =>
        "const script = document.createElement(\"script\");\n"
        + $"script.src = `{root}{KefinTweaksStore.EntryScript}`;\n"
        + "script.async = true;\n"
        + "document.head.appendChild(script);";

    /// <summary>The settings KefinTweaks' own installer would save: its defaults, with the address filled in.</summary>
    private string NewSettings(string root)
    {
        var json = "{\"scripts\":{},\"exclusiveElsewhere\":{},\"search\":{},\"skins\":[],\"defaultSkin\":null,\"themes\":[],\"customMenuLinks\":[],\"optionalIncludes\":[]}";
        var file = Path.Combine(_store.CurrentDirectory!, "kefinTweaks-default-config.js");
        if (File.Exists(file))
        {
            var text = File.ReadAllText(file);
            var match = DefaultSettings().Match(text);
            if (match.Success && KefinTweaksSettings.ObjectAt(text, match.Index + match.Length - 1) is { } end)
            {
                json = text[(match.Index + match.Length - 1)..end];
            }
        }

        json = SetValue(json, "enabled", "true");
        json = SetValue(json, ResolvedKey, JsonSerializer.Serialize(root));
        json = SetValue(json, RootKey, JsonSerializer.Serialize(root));
        return "// KefinTweaks Configuration\n// This file is automatically generated by KefinTweaks Local\n// Do not edit manually unless you know what you're doing\n\n"
            + "window.KefinTweaksConfig = " + json + ";";
    }

    private static bool SetScript(object loader, string address)
    {
        var changed = false;
        if (Text(loader, "Src").Contains(KefinTweaksStore.EntryScript, StringComparison.OrdinalIgnoreCase))
        {
            Set(loader, "Src", address);
            changed = true;
        }

        var script = Text(loader, "Script");
        var edited = LoaderAddress().Replace(script, m => m.Groups["quote"].Value + address + m.Groups["quote"].Value);
        if (edited != script)
        {
            Set(loader, "Script", edited);
            changed = true;
        }

        return changed;
    }

    private static bool SetRoot(object settings, string root)
    {
        var script = Text(settings, "Script");
        if (!KefinTweaksSettings.Find(script, out var start, out var end))
        {
            return false;
        }

        var value = JsonSerializer.Serialize(root);
        var json = SetValue(SetValue(script[start..end], ResolvedKey, value), RootKey, value);
        Set(settings, "Script", string.Concat(script.AsSpan(0, start), json, script.AsSpan(end)));
        return true;
    }

    /// <summary>Sets one value of a JSON object and leaves every other character as it is.</summary>
    internal static string SetValue(string json, string key, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes);
        reader.Read();
        long from = -1, to = -1;
        var empty = true;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            empty = false;
            var match = reader.ValueTextEquals(key);
            reader.Read();
            var start = reader.TokenStartIndex;
            reader.Skip();
            if (match)
            {
                // The last one counts if there are several.
                (from, to) = (start, reader.BytesConsumed);
            }
        }

        if (from < 0)
        {
            return "{\n  " + JsonSerializer.Serialize(key) + ": " + value + (empty ? "\n" : ",") + json[(json.IndexOf('{', StringComparison.Ordinal) + 1)..];
        }

        return Encoding.UTF8.GetString(bytes, 0, (int)from) + value + Encoding.UTF8.GetString(bytes, (int)to, bytes.Length - (int)to);
    }

    /// <summary>What an address of KefinTweaks' folder, or of a file in it, points at.</summary>
    private static Source Kind(string address)
    {
        address = address.Trim();
        if (address.Length == 0)
        {
            return Source.None;
        }

        if (LocalAddress().IsMatch(address))
        {
            return Source.Local;
        }

        var cdn = CdnAddress().Match(address);
        if (!cdn.Success || !string.Equals(cdn.Groups["repo"].Value, Repository, StringComparison.OrdinalIgnoreCase))
        {
            return Source.Other;
        }

        return cdn.Groups["version"].Value.ToLowerInvariant() is "" or "latest" ? Source.Latest : Source.Chosen;
    }

    private Found Look()
    {
        var found = new Found();
        found.Plugin = _plugins.Plugins
            .Select(p => p.Instance)
            .FirstOrDefault(i => i?.GetType().Namespace?.StartsWith("Jellyfin.Plugin.JavaScriptInjector", StringComparison.Ordinal) == true) as IHasPluginConfiguration;
        var config = found.Plugin?.Configuration;
        if (config?.GetType().GetProperty("CustomJavaScripts")?.GetValue(config) is not IList entries)
        {
            return found;
        }

        found.Config = config;
        foreach (var entry in entries.Cast<object?>().OfType<object>())
        {
            var name = Text(entry, "Name");
            if (name == KefinTweaksSettings.EntryName)
            {
                found.Settings ??= entry;
            }
            else if (name != InjectorName && !name.StartsWith(KefinTweaksSettings.EntryName, StringComparison.Ordinal))
            {
                var address = Address(entry);
                // One that is turned on comes before one that was left behind.
                if (address is not null && (found.Loader is null || (!On(found.Loader) && On(entry))))
                {
                    (found.Loader, found.ScriptText) = (entry, address);
                }

                found.LoaderUnclear |= address is null && On(entry) && Text(entry, "Script").Contains(KefinTweaksStore.EntryScript, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (found.Loader is not null)
        {
            found.LoaderOn = On(found.Loader);
            found.Script = found.LoaderOn ? Kind(found.ScriptText) : Source.None;
        }

        if (found.Settings is not null)
        {
            found.SettingsOn = On(found.Settings);
            var script = Text(found.Settings, "Script");
            if (KefinTweaksSettings.Find(script, out var start, out var end))
            {
                using var json = JsonDocument.Parse(script[start..end]);
                found.RootText = json.RootElement.TryGetProperty(RootKey, out var root) && root.ValueKind == JsonValueKind.String ? root.GetString()! : string.Empty;
                found.Root = Kind(found.RootText);
                found.Readable = true;
            }
        }

        return found;
    }

    /// <summary>The address an entry loads KefinTweaks from, or null if it doesn't.</summary>
    private static string? Address(object entry)
    {
        var src = Text(entry, "Src");
        if (src.Contains(KefinTweaksStore.EntryScript, StringComparison.OrdinalIgnoreCase))
        {
            return src;
        }

        var match = LoaderAddress().Match(Text(entry, "Script"));
        return match.Success ? match.Groups["address"].Value : null;
    }

    private SetupStatus Describe(Found now)
    {
        var state = "elsewhere";
        var source = now.Root == Source.None || (now.Root == Source.Local && now.Script != Source.None) ? now.ScriptText : now.RootText;
        if (now.Config is null)
        {
            state = "noInjector";
        }
        else if (now.Settings is null ? now.Loader is null && now.LoaderUnclear : !now.Readable)
        {
            state = "unreadable";
        }
        else if (now.Settings is null && now.Loader is null)
        {
            state = "notAdded";
        }
        else if ((now.Loader is not null && !now.LoaderOn) || (now.Settings is not null && !now.SettingsOn))
        {
            state = "off";
        }
        else if (now.Settings is null || now.Root == Source.None)
        {
            state = "unfinished";
        }
        else if (now.Root == Source.Local && (now.Script is Source.Local or Source.None))
        {
            state = "here";
        }

        return new SetupStatus(state, state == "elsewhere" ? source : string.Empty, LocalRoot);
    }

    [GeneratedRegex(@"(?<quote>[""'`])(?<address>(?:https?://|/)[^""'`\s\\{}$]*?kefinTweaks-plugin\.js(?:\?[^""'`\s\\{}$]*)?)\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex LoaderAddress();

    [GeneratedRegex(@"^(?:https?://[^/]+)?(?:/[^?#]*)?/KefinTweaksLocal/files/", RegexOptions.IgnoreCase)]
    private static partial Regex LocalAddress();

    [GeneratedRegex(@"^(?:https?:)?//(?:[a-z0-9-]+\.)?jsdelivr\.net/gh/(?<repo>[^/@]+/[^/@]+)(?:@(?<version>[^/]+))?(?:/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CdnAddress();

    [GeneratedRegex(@"window\.KefinTweaksDefaultConfig\s*=\s*\{")]
    private static partial Regex DefaultSettings();

    /// <summary>What was found in JavaScript Injector's settings.</summary>
    private sealed class Found
    {
        public IHasPluginConfiguration? Plugin { get; set; }

        public BasePluginConfiguration? Config { get; set; }

        /// <summary>Gets or sets the entry with the script that loads KefinTweaks.</summary>
        public object? Loader { get; set; }

        public bool LoaderOn { get; set; }

        /// <summary>Gets or sets a value indicating whether an entry mentions that script, but not with an address that can be changed.</summary>
        public bool LoaderUnclear { get; set; }

        public Source Script { get; set; }

        public string ScriptText { get; set; } = string.Empty;

        /// <summary>Gets or sets the entry with KefinTweaks' settings.</summary>
        public object? Settings { get; set; }

        public bool SettingsOn { get; set; }

        /// <summary>Gets or sets a value indicating whether the settings are in the form KefinTweaks saves.</summary>
        public bool Readable { get; set; }

        public Source Root { get; set; }

        public string RootText { get; set; } = string.Empty;
    }
}

/// <summary>
/// Where KefinTweaks loads from: here, elsewhere, unfinished (its installer was never completed), off, notAdded, unreadable or noInjector.
/// </summary>
public record SetupStatus(string State, string Source, string LocalRoot);
