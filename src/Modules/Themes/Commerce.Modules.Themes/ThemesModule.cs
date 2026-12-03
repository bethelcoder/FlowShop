using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Commerce.Modules.Themes;

public static class ThemesModule
{
    public static IServiceCollection AddThemesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ThemeOptions>(configuration.GetSection("Themes"));
        services.AddSingleton<LiquidThemeRenderer>();
        return services;
    }
}
