using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KefinTweaksLocal.Services;

/// <summary>Puts <see cref="PublicScriptHook"/> in front of Jellyfin's own request pipeline.</summary>
public class PublicScriptStartupFilter : IStartupFilter
{
    private readonly PublicScriptHook _hook;

    public PublicScriptStartupFilter(PublicScriptHook hook)
    {
        _hook = hook;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextStep) => _hook.InvokeAsync(context, nextStep));
        next(app);
    };
}

/// <summary>
/// Takes the private part of KefinTweaks' settings out of JavaScript Injector's public script as Jellyfin serves it, and
/// adds a small loader that fetches them for signed-in users. Nothing in the other plugin or its settings is changed.
/// </summary>
public class PublicScriptHook
{
    private static readonly Lazy<string> Loader = new(() =>
    {
        using var stream = typeof(PublicScriptHook).Assembly.GetManifestResourceStream($"{typeof(Plugin).Namespace}.Inject.privateSettings.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private readonly IServerConfigurationManager _serverConfig;
    private readonly ILogger<PublicScriptHook> _logger;

    public PublicScriptHook(IServerConfigurationManager serverConfig, ILogger<PublicScriptHook> logger)
    {
        _serverConfig = serverConfig;
        _logger = logger;
    }

    private string BaseUrl
    {
        get
        {
            var b = (((NetworkConfiguration)_serverConfig.GetConfiguration("network")).BaseUrl ?? string.Empty).Trim().TrimEnd('/');
            return b.Length == 0 || b.StartsWith('/') ? b : "/" + b;
        }
    }

    public async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        // Before anything else: this runs for every request.
        var path = context.Request.Path.Value ?? string.Empty;
        if (!path.EndsWith("/JavaScriptInjector/public.js", StringComparison.OrdinalIgnoreCase)
            || !HttpMethods.IsGet(context.Request.Method)
            || Plugin.Instance?.Configuration.HideSettingsUntilSignIn != true)
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Ask for the plain file so it can be edited.
        var gzip = context.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase);
        context.Request.Headers.Remove("Accept-Encoding");
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");
        context.Request.Headers.Remove("Range");

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }

        var bytes = buffer.ToArray();
        if (context.Response.StatusCode == StatusCodes.Status200OK && context.Response.Headers.ContentEncoding.Count == 0)
        {
            var edited = Edit(Encoding.UTF8.GetString(bytes));
            if (edited is not null)
            {
                bytes = Encoding.UTF8.GetBytes(edited);
                context.Response.Headers.ETag = default;
                context.Response.Headers.LastModified = default;
                context.Response.Headers.CacheControl = "no-cache";
            }

            if (gzip && bytes.Length > 1024)
            {
                using var packed = new MemoryStream();
                using (var zip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                {
                    zip.Write(bytes);
                }

                bytes = packed.ToArray();
                context.Response.Headers.ContentEncoding = "gzip";
                context.Response.Headers.Vary = "Accept-Encoding";
            }
        }

        context.Response.ContentLength = bytes.Length;
        await original.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
    }

    private string? Edit(string script)
    {
        if (!KefinTweaksSettings.Contains(script))
        {
            return null;
        }

        try
        {
            var loader = Loader.Value
                .Replace("'{{BASE_URL}}'", JsonSerializer.Serialize(BaseUrl), StringComparison.Ordinal)
                .Replace("{{MARKER}}", KefinTweaksSettings.PartialMarker, StringComparison.Ordinal);
            var edited = KefinTweaksSettings.Redact(script, loader);
            if (edited is not null)
            {
                return edited;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or TargetInvocationException)
        {
            _logger.LogDebug(ex, "Couldn't read KefinTweaks' settings");
        }

        // Served as it is, so KefinTweaks keeps working.
        _logger.LogWarning("KefinTweaks' settings are in a form this version doesn't know, so they are still readable without signing in");
        return null;
    }
}
