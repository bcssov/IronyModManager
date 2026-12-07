using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IronyModManager.Localization.ResourceProviders;

namespace IronyModManager.Headless;

internal sealed class EngineLocalizationResources : BaseLocalizationResourceProvider, IDefaultLocalizationResourceProvider
{
    public override string RootPath => Path.Combine(AppContext.BaseDirectory, "Localization");

    public IEnumerable<string> GetAvailableLocales() =>
        Directory.EnumerateFiles(RootPath, "*.json").Select(Path.GetFileNameWithoutExtension);
}
