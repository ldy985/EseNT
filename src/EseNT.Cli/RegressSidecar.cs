using System.Globalization;
using System.Text;
using System.Text.Json;
using EseNT.Core;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Redo;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Cli;

/// <summary>Optional per-case settings next to a regression sample (regress.json).</summary>
internal sealed class RegressSidecar
{
    /// <summary>Open with EseOpenOptions.CorrectSingleBitErrors.</summary>
    public bool CorrectSingleBitErrors { get; set; }

    /// <summary>When set the case passes only if the open or read fails with this exception type name (the real engine refuses the file too).</summary>
    public string? ExpectError { get; set; }

    /// <summary>When set, a second run with default options must fail with this exception type name.</summary>
    public string? DefaultMustFail { get; set; }

    /// <summary>When set, the number of in-memory corrections the run must report.</summary>
    public int? ExpectCorrections { get; set; }

    /// <summary>Open with EseOpenOptions.AllowShadowCatalogFallback.</summary>
    public bool AllowShadowCatalogFallback { get; set; }

    /// <summary>When set, whether the run must report that the catalog was read from the shadow copy.</summary>
    public bool? ExpectShadow { get; set; }

    /// <summary>Free text (what the engine did, why this case exists).</summary>
    public string? Note { get; set; }

    public EseOpenOptions? ToOptions() => CorrectSingleBitErrors || AllowShadowCatalogFallback
        ? new EseOpenOptions { CorrectSingleBitErrors = CorrectSingleBitErrors, AllowShadowCatalogFallback = AllowShadowCatalogFallback }
        : null;

    public static RegressSidecar Load(string path)
    {
        if (!File.Exists(path))
        {
            return new RegressSidecar();
        }

        return System.Text.Json.JsonSerializer.Deserialize<RegressSidecar>(File.ReadAllText(path),
                   SidecarOptions)
               ?? new RegressSidecar();
    }

    internal static readonly System.Text.Json.JsonSerializerOptions SidecarOptions = new() { PropertyNameCaseInsensitive = true };
}
