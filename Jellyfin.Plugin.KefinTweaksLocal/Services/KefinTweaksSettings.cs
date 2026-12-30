using System.Collections;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Plugins;

namespace Jellyfin.Plugin.KefinTweaksLocal.Services;

/// <summary>
/// KefinTweaks keeps its settings as a script ("KefinTweaks-Config") in the JavaScript Injector plugin, which puts it in a
/// file anyone can open. This splits those settings in what the sign-in screen needs and the rest (menu links, home
/// screen sections and anything unknown), which only signed-in users get.
/// </summary>
public static partial class KefinTweaksSettings
{
    public const string EntryName = "KefinTweaks-Config";

    /// <summary>In the settings a signed-out browser gets. They must never be saved over the real ones.</summary>
    public const string PartialMarker = "kefinTweaksLocalSignedOutCopy";

    // Looks and switches. KefinTweaks reads these while the page opens, before anyone has signed in.
    private static readonly HashSet<string> PublicKeys = new(StringComparer.Ordinal)
    {
        "enabled", "kefinTweaksRoot", "kefinTweaksRootResolved", "configVersion", "scripts",
        "skins", "defaultSkin", "themes", "optionalIncludes",
        "search", "infiniteScroll", "watchlist", "flattenSingleSeasonShows", "seriesInfo", "versionPreferences",
        "thumbnailScrubber", "exclusiveElsewhere", "watchTogether", "multiUserSession"
    };

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.Default };

    /// <summary>The complete settings, read from the JavaScript Injector plugin, or null if there are none.</summary>
    public static JsonObject? Read(IPluginManager plugins)
    {
        foreach (var plugin in plugins.Plugins)
        {
            var instance = plugin.Instance;
            if (instance is null || instance.GetType().Namespace?.StartsWith("Jellyfin.Plugin.JavaScriptInjector", StringComparison.Ordinal) != true)
            {
                continue;
            }

            var config = instance.GetType().GetProperty("Configuration")?.GetValue(instance);
            if (config?.GetType().GetProperty("CustomJavaScripts")?.GetValue(config) is not IEnumerable entries)
            {
                return null;
            }

            foreach (var entry in entries)
            {
                var type = entry?.GetType();
                if (type?.GetProperty("Name")?.GetValue(entry) as string == EntryName
                    && type.GetProperty("Script")?.GetValue(entry) is string script
                    && Find(script, out var start, out var end))
                {
                    return JsonNode.Parse(script[start..end]) as JsonObject;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// JavaScript Injector's public script with the private settings taken out, or null if it has no KefinTweaks settings.
    /// </summary>
    public static string? Redact(string publicScript, string loader)
    {
        // Each script is in there as a JSON string: /* User Script: KefinTweaks-Config */ ... var code = "...";
        var match = SerializedEntry().Match(publicScript);
        if (match.Success)
        {
            var code = match.Groups["code"];
            var script = JsonSerializer.Deserialize<string>(code.Value) ?? string.Empty;
            var edited = RedactScript(script, loader);
            return edited is null
                ? null
                : string.Concat(publicScript.AsSpan(0, code.Index), JsonSerializer.Serialize(edited), publicScript.AsSpan(code.Index + code.Length));
        }

        // Older versions of that plugin put the script in as it is.
        return RedactScript(publicScript, loader);
    }

    /// <summary>Whether a script holds KefinTweaks settings.</summary>
    public static bool Contains(string script) => Assignment().IsMatch(script);

    private static string? RedactScript(string script, string loader)
    {
        if (!Find(script, out var start, out var end) || JsonNode.Parse(script[start..end]) is not JsonObject all)
        {
            return null;
        }

        var visible = new JsonObject { [PartialMarker] = true };
        foreach (var (key, value) in all)
        {
            if (PublicKeys.Contains(key))
            {
                visible[key] = value?.DeepClone();
            }
        }

        var rest = end < script.Length && script[end] == ';' ? end + 1 : end;
        return new StringBuilder(script.Length)
            .Append(script, 0, start)
            .Append(visible.ToJsonString(Readable))
            .Append(";\n")
            .Append(loader)
            .Append('\n')
            .Append(script, rest, script.Length - rest)
            .ToString();
    }

    /// <summary>Finds the settings object in <c>window.KefinTweaksConfig = {...};</c>.</summary>
    internal static bool Find(string script, out int start, out int end)
    {
        start = end = 0;
        var match = Assignment().Match(script);
        if (!match.Success)
        {
            return false;
        }

        start = match.Index + match.Length - 1;
        if (ObjectAt(script, start) is not { } found)
        {
            // Edited by hand into something that isn't JSON.
            return false;
        }

        end = found;
        return true;
    }

    /// <summary>Where the JSON object that starts at <paramref name="start"/> ends, or null if it isn't valid JSON.</summary>
    internal static int? ObjectAt(string script, int start)
    {
        var bytes = Encoding.UTF8.GetBytes(script[start..]);
        try
        {
            var reader = new Utf8JsonReader(bytes);
            reader.Read();
            reader.Skip();
            return start + Encoding.UTF8.GetCharCount(bytes, 0, (int)reader.BytesConsumed);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"window\.KefinTweaksConfig\s*=\s*\{")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"/\* User Script: KefinTweaks-Config \*/[^\r\n]*\r?\n(?:[^\r\n]*\r?\n){0,3}?\s*var code = (?<code>""[^\r\n]*"");")]
    private static partial Regex SerializedEntry();
}
