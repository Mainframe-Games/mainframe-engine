using System.Diagnostics;
using System.Security.Cryptography;

namespace MainframeEngine.Cli;

/// <summary>
/// <c>mfe add dlss</c>: downloads NVIDIA's DLSS SDK (a pinned version, each file checked) and compiles the engine's shim over
/// it, on this machine only: the SDK may not be passed on with the engine (docs/rendering/post-processing.md#dlss).
/// </summary>
internal static class AddDlss
{
    private const string Source = "https://raw.githubusercontent.com/NVIDIA/DLSS/v" + DlssFiles.Version + "/";
    private const string License = "LICENSE.txt";
    private const string StaticLibrary = "lib/Linux_x86_64/libnvsdk_ngx.a";
    private const string Library = "lib/Linux_x86_64/rel/" + DlssFiles.Library;

    // SHA-256 of each file at the tag v310.9.16.
    private static readonly (string Path, string Sha256)[] Files =
    [
        (License, "d4216e39ebef5f9b50a6712ebb37beeb5379862a67733a9999c651f21592aaf0"),
        ("include/nvsdk_ngx.h", "dc38e7467cf415379c9d12ae1b6e4a494c453ed92720fb53e92aecb523e7b848"),
        ("include/nvsdk_ngx_defs.h", "ea23f33497cd274860d1c25a97644fce807dcb0037c594547203343103fad03e"),
        ("include/nvsdk_ngx_defs_vk.h", "0a24d0861ace7d6b9362a67b7f08bea1b33ea123c5ce730b19133de8a891d031"),
        ("include/nvsdk_ngx_helpers.h", "5bcbadfe7478b802cf6d3aca4dc5ddd7d0889b99726e69c63f9e9bd555f44471"),
        ("include/nvsdk_ngx_helpers_cuda.h", "f2851a76107bdf4fbcb7b261f3c35573c312d8ecb4bc18fb02d9e2cec7705042"),
        ("include/nvsdk_ngx_helpers_d3d.h", "ec75224f36ed6580baaf250fa83620405ad81a1d98c2c436654a0c9cf6a6b8ba"),
        ("include/nvsdk_ngx_helpers_vk.h", "c192bff72138f12f770db48e12c1d8f712dfc81ea0e8e055ebb27d8dd1b31623"),
        ("include/nvsdk_ngx_params.h", "943bc8cc5cdae03b6303016fbad3183636f2335ae27a2d18776798c3b4efabbc"),
        ("include/nvsdk_ngx_vk.h", "2d364ce7132881eb669e9498fd570d74cba563b1fbebc82c235f8e1ad2dd8b6d"),
        (StaticLibrary, "d3c50bb0d9624fc35e502a8e929b8fc1e2b505017ebdb84c0d5b627e11a235df"),
        (Library, "30982c937afed85c96b8d313323de9a650a2eec6de1bb0f714b21750f4ce98f6"),
    ];

    public static int Run(CommandLine command, TextWriter output)
    {
        var accepted = command.Flag("--accept-license");
        var again = command.Flag("--force");
        command.EnsureAllUsed();
        if (command.Positionals.Count > 0)
            throw new UsageException($"unexpected argument '{command.Positionals[0]}'");
        if (!DlssFiles.IsPlatformSupported)
            throw new InputException("the engine runs DLSS on Linux (x64) only so far. Here the mode Dlss is TAAU.");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        return Install(DlssFiles.UserFolder, accepted, again, path => http.GetByteArrayAsync(new Uri(Source + path)).GetAwaiter().GetResult(), output);
    }

    /// <summary>Installs into <paramref name="folder"/>, which is only touched once every file is right and the shim compiled.</summary>
    internal static int Install(string folder, bool accepted, bool again, Func<string, byte[]> download, TextWriter output)
    {
        // The shim is the engine's: a newer engine compiles its own again.
        var shim = Embedded("mfdlss.h") + Embedded("mfdlss.c");
        var stamp = Path.Combine(folder, "shim.sha256");
        var shimHash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(shim)));
        if (!again && File.Exists(Path.Combine(folder, DlssFiles.Library)) && File.Exists(stamp) && File.ReadAllText(stamp) == shimHash)
        {
            output.WriteLine($"DLSS {DlssFiles.Version} is in {folder} already (--force does it again).");
            return 0;
        }

        if (!accepted)
        {
            output.WriteLine($"""
                DLSS is NVIDIA's, under NVIDIA's licence, not the engine's:
                  {Source}{License}
                Among other things a game that ships with it shows NVIDIA's mark, and NVIDIA is told before a commercial release.
                Read it, then run this again with --accept-license. It downloads about 60 MB to {folder}.
                """);
            return 2;
        }

        var parent = Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(parent);
        var work = Directory.CreateTempSubdirectory("mfe-dlss-").FullName;
        var next = Path.Combine(parent, $".{DlssFiles.Version}-{Environment.ProcessId}"); // beside the folder: moved in one step
        try
        {
            foreach (var (path, sha256) in Files)
            {
                byte[] data;
                try
                {
                    data = download(path);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
                {
                    throw new InputException($"{Source}{path} did not download: {e.Message}");
                }

                var actual = Convert.ToHexStringLower(SHA256.HashData(data));
                if (actual != sha256)
                    throw new InputException($"{Source}{path} is not the file that the engine expects (SHA-256 {actual}, expected {sha256}). Nothing was installed.");
                var file = Path.Combine(work, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, data);
            }

            Directory.CreateDirectory(next);
            Compile(work, Path.Combine(next, DlssFiles.Shim));
            File.Copy(Path.Combine(work, Library), Path.Combine(next, DlssFiles.Library));
            File.Copy(Path.Combine(work, License), Path.Combine(next, "NVIDIA-DLSS-LICENSE.txt"));
            File.WriteAllText(Path.Combine(next, Path.GetFileName(stamp)), shimHash);
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            Directory.Move(next, folder);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
            if (Directory.Exists(next))
                Directory.Delete(next, recursive: true);
        }

        output.WriteLine($"""
            DLSS {DlssFiles.Version} is in {folder}, for every game on this machine.
            Turn it on with "scaling3DMode": "Dlss" under "rendering" in project.mfproj, and "scaling3DScale" 0.667 (Quality) to 0.5 (Performance), or 1 for DLAA.
            """);
        return 0;
    }

    private static void Compile(string work, string shim)
    {
        foreach (var name in new[] { "mfdlss.h", "mfdlss.c" })
            File.WriteAllText(Path.Combine(work, name), Embedded(name));
        var compiled = Path.Combine(work, "mfdlss.o");
        Start("cc", ["-std=gnu11", "-O2", "-fPIC", "-fvisibility=hidden", "-isystem", Path.Combine(work, "include"), "-c", Path.Combine(work, "mfdlss.c"), "-o", compiled]);
        Start("c++", ["-shared", "-o", shim, compiled, Path.Combine(work, StaticLibrary), "-Wl,--exclude-libs,ALL", "-Wl,--no-undefined", "-ldl", "-lpthread"]);
    }

    private static void Start(string compiler, string[] arguments)
    {
        var start = new ProcessStartInfo(compiler, arguments) { RedirectStandardError = true };
        try
        {
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InputException($"{compiler} failed. It needs the Vulkan headers (vulkan-headers, libvulkan-dev).\n{errors}");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InputException($"there is no {compiler}. DLSS needs a C and C++ compiler once (gcc or clang) and the Vulkan headers.");
        }
    }

    private static string Embedded(string name)
    {
        using var stream = typeof(AddDlss).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
