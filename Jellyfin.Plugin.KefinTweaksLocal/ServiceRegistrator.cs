using Jellyfin.Plugin.KefinTweaksLocal.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.KefinTweaksLocal;

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<KefinTweaksStore>();
        serviceCollection.AddSingleton<PublicScriptHook>();
        serviceCollection.AddSingleton<KefinTweaksSetup>();
        serviceCollection.AddHostedService(services => services.GetRequiredService<KefinTweaksSetup>());

        // Runs in front of Jellyfin's own request pipeline, so it can edit what the JavaScript Injector plugin answers.
        serviceCollection.AddTransient<IStartupFilter, PublicScriptStartupFilter>();
    }
}
