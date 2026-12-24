namespace MainframeEngine;

/// <summary>
/// The address of the 2.0 upgrade guide's entries (docs/upgrade/2.0/patterns.md), for the engine's
/// <c>[Obsolete]</c> markings: the compiler reports the id instead of CS0618 and links to the entry.
/// The ids of the current markings are constants here; 2.0 has none, it removed what 1.3 had marked (MF2008, MF2009).
/// </summary>
internal static class UpgradeGuide
{
    /// <summary><see cref="ObsoleteAttribute.UrlFormat"/>: <c>{0}</c> is the diagnostic id, which is the entry's anchor.</summary>
    public const string UrlFormat = "https://github.com/Mainframe-Games/mainframe-engine/blob/main/docs/upgrade/2.0/patterns.md#{0}";
}
