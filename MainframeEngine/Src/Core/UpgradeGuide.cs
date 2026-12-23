namespace MainframeEngine;

/// <summary>
/// The ids and the address of the 2.0 upgrade guide's entries (docs/upgrade/2.0/patterns.md), for the engine's
/// <c>[Obsolete]</c> markings: the compiler reports the id instead of CS0618 and links to the entry.
/// </summary>
internal static class UpgradeGuide
{
    /// <summary><see cref="ObsoleteAttribute.UrlFormat"/>: <c>{0}</c> is the diagnostic id, which is the entry's anchor.</summary>
    public const string UrlFormat = "https://github.com/Mainframe-Games/mainframe-engine/blob/main/docs/upgrade/2.0/patterns.md#{0}";

    /// <summary>The legacy <c>Engine</c> hooks (<c>OnUpdate</c>, <c>OnShadowPass</c>, <c>OnRenderMainPass</c>).</summary>
    public const string LegacyEngineHooks = "MF2008";

    /// <summary>The file names from before ADR 0249 (<c>FileExtensions.Legacy</c>).</summary>
    public const string LegacyFileNames = "MF2009";
}
