# SkyCD Split Catalog

Adds **File → Split...** to SkyCD 3.0. The command cuts the entries of the open catalog into numbered part catalogs at entry boundaries, using any loaded format that can write and read back the parts.

Install **Split Catalog** from **Options → Plugins → Browse** and restart SkyCD.

## Build and test

Use the .NET 10 SDK and a SkyCD checkout that provides the host UI and test support. The default checkout location is `.host/SkyCD`. Set `SkyCDHostRoot` to use an existing checkout.

```sh
git clone https://github.com/SkyCD/SkyCD.git .host/SkyCD
git -C .host/SkyCD checkout 13821e296b50c6aec2440528609ad1eab20f386f
dotnet restore src/SkyCD.Plugin.Feature.Split/SkyCD.Plugin.Feature.Split.csproj --locked-mode
dotnet test tests/SkyCD.Plugin.Feature.Split.Tests/SkyCD.Plugin.Feature.Split.Tests.csproj --configuration Release
```

The SDK and the published export format packages are restored from the SkyCD GitHub Packages feed. Supply credentials with package read access if the feed requires authentication. The host supplies `SkyCD.SDK` and `SkyCD.UI` at runtime.

```sh
dotnet pack src/SkyCD.Plugin.Feature.Split/SkyCD.Plugin.Feature.Split.csproj -c Release --no-restore
```

## Host integration tests

The **SkyCD host integration** workflow runs on pull requests and can also be started from the Actions tab. It builds this checkout and runs the Split host tests from a pinned SkyCD revision.

To run locally, check out SkyCD beside this repository at the revision pinned in `.github/workflows/host-integration.yml`. From this repository:

```sh
pwsh -File ../SkyCD/tools/scripts/ci/test-standalone-plugin.ps1 -PluginProject src/SkyCD.Plugin.Feature.Split/SkyCD.Plugin.Feature.Split.csproj
```

## Releases

After a version bump merges, tag the commit with the package version prefixed by `v`. GitHub Actions builds the package, publishes it to GitHub Packages, and attaches it to the GitHub Release. The Pages workflow regenerates the marketplace manifest and the NuGet registration feed from published releases.

To mirror an existing tagged version, run **Plugin NuGet** with that version. To regenerate metadata for all published releases, run **Publish marketplace feed**.
[Marketplace manifest](https://skycd.github.io/SkyCD.Plugin.Feature.Split/plugins.json) · [NuGet service index](https://skycd.github.io/SkyCD.Plugin.Feature.Split/index.json)

## License

This plugin is licensed under BSD-3-Clause. The license matches the archived legacy [SkyCD Split](https://github.com/SkyCD/Split) tool, which this plugin replaces for SkyCD 3.0. See [LICENSE](LICENSE).
