using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MainframeEngine;

/// <summary>
/// Builds a game's compute kernel ahead of time (docs/shaders/compute.md; the compute counterpart of
/// <see cref="SurfaceShaderBuild"/>, run by mf-shaders): one slangc run of <c>x.comp.slang</c> writes
/// <c>x.comp.slang.spv</c>, and its <c>-reflection-json</c> gives <c>x.comp.slang.mflayout.json</c>
/// (<see cref="ComputeShaderLayout"/>). <c>x.comp.slang.mfspvlock</c>'s first line hashes the kernel and its layout (what
/// <see cref="ComputeShader"/> checks at load); each further line hashes a file slangc read, as for surface shaders.
/// </summary>
public static class ComputeShaderBuild
{
    /// <summary>The file name ending that marks a compute kernel.</summary>
    public const string Extension = ".comp.slang";

    /// <summary>The SPIR-V file's suffix after the kernel's path.</summary>
    public const string SpvSuffix = ".spv";

    /// <summary>Revision of how kernels are built: bump it to make every compute lock stale.</summary>
    public const int Revision = 1;

    /// <summary>True when <paramref name="path"/> names a compute kernel source.</summary>
    public static bool IsComputeShader(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The lock's first line: the kernel's text, its layout and <see cref="Revision"/>.</summary>
    public static string Hash(string source, ComputeShaderLayout layout)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(layout);
        var text = new StringBuilder("compute ").Append(Revision.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append(source.ReplaceLineEndings("\n")).Append("\n//==\n").Append(layout.Write());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>True when the SPIR-V exists and the lock's first line matches the kernel and layout as they are (the load check).</summary>
    public static bool IsUpToDate(string shaderPath, string source, ComputeShaderLayout layout) =>
        ContentFiles.Exists(shaderPath + SpvSuffix) && SurfaceShaderBuild.ReadLock(shaderPath) is [var first, ..] && first == Hash(source, layout);

    /// <summary>
    /// True when the kernel's SPIR-V, layout and lock are current, and every file the lock lists still hashes the same
    /// (<c>mf-shaders check</c>).
    /// </summary>
    /// <exception cref="FormatException">The layout file does not read.</exception>
    public static bool IsUpToDate(string shaderPath, string includeDirectory)
    {
        var layoutPath = shaderPath + FileExtensions.ShaderLayout;
        if (!File.Exists(layoutPath))
            return false;
        var layout = ComputeShaderLayout.Read(File.ReadAllText(layoutPath), Path.GetFileName(shaderPath));
        if (!IsUpToDate(shaderPath, File.ReadAllText(shaderPath), layout))
            return false;
        var directory = Path.GetDirectoryName(Path.GetFullPath(shaderPath))!;
        foreach (var line in SurfaceShaderBuild.ReadLock(shaderPath).Skip(1))
        {
            var space = line.LastIndexOf(' ');
            if (space < 0)
                return false;
            var file = SurfaceShaderBuild.Resolve(line[..space], includeDirectory, directory);
            if (!File.Exists(file) || SurfaceShaderBuild.FileHash(file) != line[(space + 1)..])
                return false;
        }

        return true;
    }

    /// <summary>Builds one kernel when it is stale. Returns true when it compiled, false when it was up to date.</summary>
    /// <exception cref="InvalidOperationException">slangc failed (its output is in the message) or was not found.</exception>
    /// <exception cref="FormatException">The kernel binds something other than storage buffers and one push block.</exception>
    public static bool Build(string shaderPath, string includeDirectory, string? slangc = null)
    {
        shaderPath = Path.GetFullPath(shaderPath);
        includeDirectory = Path.GetFullPath(includeDirectory);
        if (IsUpToDate(shaderPath, includeDirectory))
            return false;
        var compiler = SurfaceShaderBuild.CheckedSlangc(slangc);
        var source = File.ReadAllText(shaderPath);
        var name = Path.GetFileName(shaderPath);
        var temp = Directory.CreateTempSubdirectory("mf-compute-").FullName;
        try
        {
            var json = Path.Combine(temp, "reflection.json");
            var depfile = Path.Combine(temp, "kernel.d");
            var spv = Path.Combine(temp, "kernel.spv");
            string[] arguments =
            [
                .. SurfaceShaderBuild.SlangcArguments(shaderPath, "compute", includeDirectory, Path.GetDirectoryName(shaderPath)!, spv),
                "-depfile", depfile, "-reflection-json", json,
            ];
            var (exitCode, errors) = SurfaceShaderBuild.RunSlangc(compiler, arguments);
            if (exitCode != 0)
                throw new InvalidOperationException($"slangc failed for {shaderPath} (exit code {exitCode.ToString(CultureInfo.InvariantCulture)}):\n{errors}");

            // The layout is checked before anything is written: a kernel the engine can't bind leaves no outputs.
            var layout = ComputeShaderLayout.FromReflection(File.ReadAllText(json), name);
            var realShader = SurfaceShaderBuild.RealPath(shaderPath);
            var realTemp = SurfaceShaderBuild.RealPath(temp);
            var dependencies = new SortedSet<string>(StringComparer.Ordinal);
            if (File.Exists(depfile))
                foreach (var file in SurfaceShaderBuild.ReadDepfile(File.ReadAllText(depfile)))
                {
                    var full = SurfaceShaderBuild.RealPath(file);
                    if (!full.StartsWith(realTemp + Path.DirectorySeparatorChar, StringComparison.Ordinal) && full != realShader)
                        dependencies.Add(full);
                }

            File.Copy(spv, shaderPath + SpvSuffix, overwrite: true);
            File.WriteAllText(shaderPath + FileExtensions.ShaderLayout, layout.Write());
            var directory = SurfaceShaderBuild.RealPath(Path.GetDirectoryName(shaderPath)!);
            var realIncludes = SurfaceShaderBuild.RealPath(includeDirectory);
            var text = new StringBuilder(Hash(source, layout)).Append('\n');
            foreach (var dependency in dependencies)
                text.Append(SurfaceShaderBuild.LockEntry(dependency, realIncludes, directory)).Append(' ')
                    .Append(SurfaceShaderBuild.FileHash(dependency)).Append('\n');
            File.WriteAllText(shaderPath + SurfaceShaderBuild.LockExtension, text.ToString());
            return true;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
