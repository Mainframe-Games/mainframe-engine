using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using MainframeEngine.Studio;

namespace MainframeEngine.Tests.Studio;

/// <summary>Tests do not see the plugins of the computer they run on, and leave its list of them alone.</summary>
internal static class PluginCacheOfTests
{
    [ModuleInitializer]
    [SuppressMessage("Usage", "CA2255", Justification = "Before any test, whichever it is.")]
    internal static void Use() =>
        Environment.SetEnvironmentVariable(PluginScanner.CacheVariable, Path.Combine(Path.GetTempPath(), $"mf-tests-plugins-{Environment.ProcessId}.json"));
}
