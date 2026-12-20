using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Services;
using SkyCD.SDK.Capabilities.Provisioning;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class LegacyCscdFixture
{
    internal static LegacyCscdPlugin Create() => new(services: new LegacyProvider());

    private sealed class LegacyProvider : IPluginServiceContainer
    {
        private readonly LegacyTextCatalogService service = new();

        public TService? GetService<TService>() where TService : class => null;

        public object? GetService(string key) => key == LegacyTextCatalogService.ServiceKey ? service : null;
    }
}
