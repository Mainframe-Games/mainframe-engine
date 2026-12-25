using MainframeEngine.Cli;

namespace MainframeEngine.Tests.Studio;

/// <summary><c>mfe add studio</c> (docs/audio/daw.md): the package or the property, once, wherever the game says it.</summary>
public sealed class AddStudioTests : IDisposable
{
    private const string Checkout = """
        <Project>
          <PropertyGroup>
            <MainframeEnginePath>../engine</MainframeEnginePath>
          </PropertyGroup>

          <!-- <Import Project="MainframeGame.props" /> -->
          <Import Project="$(MainframeEnginePath)/build/MainframeGame.props" />
        </Project>

        """;

    private const string Desktop = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <ProjectReference Include="../Game/Game.csproj" />
          </ItemGroup>
        </Project>

        """;

    private readonly string _root = Directory.CreateTempSubdirectory("mf-mfe-add").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public AddStudioTests()
    {
        Write(ProjectSettings.FileName, "{}");
        Write("Game.Desktop/Game.Desktop.csproj", Desktop);
    }

    private string Props => Path.Combine(_root, "Directory.Build.props");

    private string DesktopFile => Path.Combine(_root, "Game.Desktop", "Game.Desktop.csproj");

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private int Add() => MfeCli.Run(["add", "studio", "--project", _root], _output, _error);

    [Fact]
    public void AGameOfACheckoutGetsThePropertyBeforeTheImport()
    {
        Write("Directory.Build.props", Checkout);
        Assert.Equal(0, Add());
        var text = File.ReadAllText(Props);
        Assert.True(text.IndexOf("<MainframeStudio>true</MainframeStudio>", StringComparison.Ordinal) < text.IndexOf("<Import Project=\"$(", StringComparison.Ordinal));
        Assert.Equal(Desktop, File.ReadAllText(DesktopFile));
        _ = System.Xml.Linq.XDocument.Parse(text);

        Assert.Equal(0, Add());
        Assert.Equal(text, File.ReadAllText(Props));
        Assert.Contains("already", _output.ToString(), StringComparison.Ordinal);

        Write("Directory.Build.props", text.Replace(">true<", ">false<", StringComparison.Ordinal));
        Assert.Equal(0, Add());
        Assert.Equal(text, File.ReadAllText(Props));
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><MainframeEngineVersion>2.0.0</MainframeEngineVersion></PropertyGroup></Project>", "$(MainframeEngineVersion)")]
    [InlineData("<Project />", "2.0.1")]
    public void AGameOfThePackageGetsAReferenceWithTheEnginesVersion(string props, string version)
    {
        Write("Directory.Build.props", props);
        Write("Game/Game.csproj", """<Project><ItemGroup><PackageReference Include="MainframeEngine" Version="2.0.1" /></ItemGroup></Project>""");
        Write("Game.Desktop/Game.Desktop.csproj", Desktop.ReplaceLineEndings("\r\n"));
        Assert.Equal(0, Add());
        var text = File.ReadAllText(DesktopFile);
        Assert.Contains($"""<PackageReference Include="MainframeEngine.Studio" Version="{version}" />""", text, StringComparison.Ordinal);
        Assert.Equal(text, text.ReplaceLineEndings("\r\n")); // the file's own line ends
        _ = System.Xml.Linq.XDocument.Parse(text);
        Assert.Equal(0, Add());
        Assert.Equal(text, File.ReadAllText(DesktopFile));
    }

    [Fact]
    public void AGameWithoutTheEngineIsRefused()
    {
        Assert.Equal(2, Add());
        Assert.Contains("PackageReference to MainframeEngine", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(Desktop, File.ReadAllText(DesktopFile));
        Assert.Equal(2, MfeCli.Run(["add", "piano", "--project", _root], _output, _error));
    }
}
