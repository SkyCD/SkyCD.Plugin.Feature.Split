using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Services;
using SkyCD.SDK.Capabilities.Provisioning;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class CscdWriterFixture
{
    internal static LegacyCscdPlugin Create()
    {
        var writer = new LegacyCscdPlugin();
        ((IRequiredPluginConsumer)writer).InitializeRequiredPlugin(new LegacyTextServices());
        return writer;
    }

    private sealed class LegacyTextServices : IPluginServiceContainer
    {
        private readonly LegacyTextCatalogService service = new();

        public TService? GetService<TService>() where TService : class => null;

        public object? GetService(string key) => key == LegacyTextCatalogService.ServiceKey ? service : null;
    }
}
