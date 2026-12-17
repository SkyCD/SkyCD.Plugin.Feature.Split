[![License](https://img.shields.io/github/license/SkyCD/SkyCD.Plugin.Feature.Split?style=flat-square)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/SkyCD/SkyCD.Plugin.Feature.Split?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.Feature.Split/releases)
[![Build status](https://img.shields.io/github/actions/workflow/status/SkyCD/SkyCD.Plugin.Feature.Split/plugin-tests.yml?branch=main&style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.Feature.Split/actions/workflows/plugin-tests.yml?branch=main)
[![Downloads](https://img.shields.io/github/downloads/SkyCD/SkyCD.Plugin.Feature.Split/total?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.Feature.Split/releases)
[![SkyCD v3.0+](https://img.shields.io/badge/SkyCD-v3.0%2B-blue?style=flat-square)](https://github.com/SkyCD/SkyCD/releases)

# Split Catalog

If your game library or collection has grown too large to handle in one file, this plugin adds a
**File → Split...** command to SkyCD that cuts the open catalog into smaller, numbered part
catalogs you can open individually. You decide the limits (a maximum number of entries per part,
a target maximum part size, or both) and where the part files are written. Splitting uses the
catalog save formats you already have installed, and the wizard warns you before writing if a part
cannot keep all of your data.

## Installation

### From the SkyCD marketplace (recommended)

1. Open SkyCD and go to **Options → Plugins**.
2. Search for "Split Catalog" in the marketplace and choose **Install**.
3. SkyCD activates the plugin; restart is not required.

### Manual installation

1. Download the latest `SkyCD.Plugin.Feature.Split.<version>.nupkg` from the
   [releases page](https://github.com/SkyCD/SkyCD.Plugin.Feature.Split/releases).
2. Rename it to `.zip`, extract it, and copy the plugin files into a new folder under your SkyCD
   plugin folder (set under **Options → Plugins → Plugin folder**).
3. In **Options → Plugins**, rescan the plugin folder if SkyCD does not pick the plugin up.

## Usage

1. Open the catalog you want to split in SkyCD.
2. Choose **File → Split...**. The Split wizard opens.
3. On the **Limits** step, set the maximum entries per part (for example `500`) and optionally a
   target maximum part size with a unit (for example `50 MB`).
4. On the **Output files** step, choose the output folder, a part file name pattern such as
   `MyLibrary-{n}.cdscd` (`#N`/`{n}` is the part number, `{total}` the part count, `{source}` the
   catalog name), and the saving format.
5. Choose **Split**. The wizard writes the parts and shows a summary of the generated files.
6. If a part would lose data in the chosen format, SkyCD asks you to review the changes and
   confirm before writing. A cancelled or failed run reports any parts already written.

## Contributing

- Report bugs and request features through [GitHub Issues](https://github.com/SkyCD/SkyCD.Plugin.Feature.Split/issues).
- To fix a bug or add a feature, fork the repository and open a pull request against `main`.
- Development setup: the current .NET SDK; check out [SkyCD](https://github.com/SkyCD/SkyCD) at `main`
  under `.host/SkyCD` (or point the MSBuild property `SkyCDHostRoot` at that checkout);
  restore requires access to the SkyCD GitHub Packages feed.
- Build and test: `dotnet build src/SkyCD.Plugin.Feature.Split/SkyCD.Plugin.Feature.Split.csproj -c Release`
  and `dotnet test tests/SkyCD.Plugin.Feature.Split.Tests/SkyCD.Plugin.Feature.Split.Tests.csproj -c Release`;
  the UI tests run with `dotnet test tests/SkyCD.Plugin.Feature.Split.Ui.Tests/SkyCD.Plugin.Feature.Split.Ui.Tests.csproj -c Release`.

## License

The BSD-3-Clause license matches the archived legacy
[SkyCD Split](https://github.com/SkyCD/Split) tool, which this plugin replaces for SkyCD 3.0.