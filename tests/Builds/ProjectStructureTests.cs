using System.Text.RegularExpressions;
using System.Xml.Linq;
using Parallel.Tests.Infrastructure;

namespace Parallel.Tests;

/// <summary>Checks that the solution, project files, resources and installer sources fit together.</summary>
public partial class ProjectStructureTests
{
    [GeneratedRegex(@"Project\(""\{FAE04EC0-[^""]+\}""\)\s*=\s*""(?<name>[^""]+)"",\s*""(?<path>[^""]+\.csproj)""")]
    private static partial Regex SolutionProject();

    [Fact]
    public void Solution_contains_exactly_the_five_projects_and_they_exist()
    {
        var projects = SolutionProject().Matches(File.ReadAllText(Repo.Path("Parallel.sln")))
            .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["path"].Value);

        Assert.Equal(["Parallel.Client", "Parallel.Client.Linux", "Parallel.Server", "Parallel.Shared", "Parallel.Tests"], projects.Keys.Order());
        foreach (var path in projects.Values)
            Assert.True(File.Exists(Repo.Path(path)), $"{path} is missing");
    }

    [Fact]
    public void Removed_projects_stay_removed()
    {
        Assert.False(Directory.Exists(Repo.Path("source", "Parallel.Server.Android")));
        Assert.False(Directory.Exists(Repo.Path("source", "Parallel.Server.Windows")));
    }

    [Fact]
    public void Client_targets_android_and_windows_and_the_server_is_portable()
    {
        string client = File.ReadAllText(Repo.Path("source", "Parallel.Client", "Parallel.Client.csproj"));
        Assert.Contains("net10.0-android", client);
        Assert.Contains("net10.0-windows", client);
        Assert.Contains("WindowsRid", client);   // the release script publishes x64 and arm64 through this property

        var server = XDocument.Load(Repo.Path("source", "Parallel.Server", "Parallel.Server.csproj"));
        Assert.Equal("net10.0", server.Descendants("TargetFramework").Single().Value);
        Assert.Empty(server.Descendants("AssemblyName"));   // the binary is called Parallel.Server, as the installers expect
    }

    private static IEnumerable<string> LinkedClientFiles() =>
        XDocument.Load(Repo.Path("tests", "Parallel.Tests.csproj"))
            .Descendants("Compile").Select(c => c.Attribute("Include")!.Value)
            .Select(p => Path.GetFullPath(Path.Combine(Repo.Path("tests"), p)));

    [Fact]
    public void Client_files_compiled_into_the_tests_exist_and_do_not_use_maui()
    {
        var files = LinkedClientFiles().ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            Assert.True(File.Exists(file), $"{file} is missing");
            Assert.DoesNotContain("Microsoft.Maui", File.ReadAllText(file));
        }
    }

    [GeneratedRegex(@"""(?<name>(ic|st)_[a-z_]+)\.png""|Resource\.Drawable\.(?<name>(ic|st)_[a-z_]+)")]
    private static partial Regex IconReference();

    [Fact]
    public void Every_icon_used_by_the_client_has_an_svg()
    {
        string client = Repo.Path("source", "Parallel.Client");
        string images = Path.Combine(client, "Resources", "Images");
        var used = Directory.EnumerateFiles(client, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => IconReference().Matches(File.ReadAllText(f)).Select(m => m.Groups["name"].Value))
            .ToHashSet();

        Assert.NotEmpty(used);
        foreach (var icon in used)
            Assert.True(File.Exists(Path.Combine(images, icon + ".svg")), $"{icon}.svg is missing");
    }

    [Fact]
    public void Icon_files_are_valid_svg()
    {
        foreach (var svg in Directory.EnumerateFiles(Repo.Path("source", "Parallel.Client", "Resources", "Images"), "*.svg"))
        {
            var root = XDocument.Load(svg).Root!;
            Assert.Equal("svg", root.Name.LocalName);
            // MAUI turns file names into Android resource names: lowercase letters, digits and underscores only.
            Assert.Matches("^[a-z][a-z0-9_]*$", Path.GetFileNameWithoutExtension(svg));
        }
    }

    private static XDocument LinuxClientProject() =>
        XDocument.Load(Repo.Path("source", "Parallel.Client.Linux", "Parallel.Client.Linux.csproj"));

    [Fact]
    public void Linux_client_is_a_portable_desktop_app_with_the_same_name_and_version()
    {
        var linux = LinuxClientProject();
        Assert.Equal("net10.0", linux.Descendants("TargetFramework").Single().Value);
        Assert.Equal("Parallel.Client", linux.Descendants("AssemblyName").Single().Value);   // the .deb starts /opt/parallel-client/Parallel.Client
        var maui = XDocument.Load(Repo.Path("source", "Parallel.Client", "Parallel.Client.csproj"));
        Assert.Equal(maui.Descendants("ApplicationDisplayVersion").First().Value, linux.Descendants("Version").Single().Value);
        Assert.Contains(linux.Descendants("PackageReference"), r => r.Attribute("Include")!.Value == "Avalonia.Desktop");
    }

    [Fact]
    public void Shared_client_files_compiled_into_the_linux_client_exist_and_do_not_use_maui()
    {
        string folder = Repo.Path("source", "Parallel.Client.Linux");
        var patterns = LinuxClientProject().Descendants("Compile").Select(c => c.Attribute("Include")!.Value).ToList();
        Assert.NotEmpty(patterns);
        foreach (var pattern in patterns)
        {
            string full = Path.GetFullPath(Path.Combine(folder, pattern));
            var files = Path.GetFileName(full).Contains('*')
                ? Directory.EnumerateFiles(Path.GetDirectoryName(full)!, Path.GetFileName(full)).ToList()
                : [full];
            Assert.NotEmpty(files);
            foreach (var file in files)
            {
                Assert.True(File.Exists(file), $"{file} is missing");
                Assert.DoesNotContain("Microsoft.Maui", File.ReadAllText(file));
            }
        }
    }

    [GeneratedRegex(@"""(?<name>(ic|st)_[a-z_]+)""")]
    private static partial Regex LinuxIconReference();

    [Fact]
    public void Every_icon_used_by_the_linux_client_has_an_svg()
    {
        string images = Repo.Path("source", "Parallel.Client", "Resources", "Images");
        var used = Directory.EnumerateFiles(Repo.Path("source", "Parallel.Client.Linux"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => LinuxIconReference().Matches(File.ReadAllText(f)).Select(m => m.Groups["name"].Value))
            .ToHashSet();

        Assert.NotEmpty(used);
        foreach (var icon in used)
            Assert.True(File.Exists(Path.Combine(images, icon + ".svg")), $"{icon}.svg is missing");
    }

    [Fact]
    public void Desktop_entry_launches_the_installed_client()
    {
        string entry = File.ReadAllText(Repo.Path("releases", "linux", "parallel-client.desktop"));
        Assert.DoesNotContain('\r', entry);
        Assert.StartsWith("[Desktop Entry]\n", entry);
        Assert.Contains("\nType=Application\n", entry);
        Assert.Contains("\nExec=parallel-client\n", entry);
        Assert.Contains("\nIcon=parallel-client\n", entry);
        Assert.Contains("\nStartupWMClass=parallel-client", entry);
        // Program.cs sets the X11 WM_CLASS the entry matches, so the dock groups the window under this launcher.
        Assert.Contains("WmClass = \"parallel-client\"", File.ReadAllText(Repo.Path("source", "Parallel.Client.Linux", "Program.cs")));
    }

    [Fact]
    public void Android_signing_keys_are_not_committed()
    {
        var ignored = File.ReadAllLines(Repo.Path(".gitignore")).Select(l => l.Trim());
        Assert.Contains("/releases/android/", ignored);
    }

    [Theory]
    [InlineData("windows/install.cmd")]
    [InlineData("windows/install.ps1")]
    [InlineData("windows/uninstall.ps1")]
    [InlineData("linux/parallel-client.desktop")]
    [InlineData("linux/parallel-server.service")]
    [InlineData("linux/parallel-server.default")]
    [InlineData("linux/postinst")]
    [InlineData("linux/prerm")]
    [InlineData("linux/postrm")]
    [InlineData("build-releases.ps1")]
    [InlineData("readme.md")]
    public void Release_sources_exist(string file) => Assert.True(File.Exists(Repo.Path("releases", file)), file);

    [Theory]
    [InlineData("postinst")]
    [InlineData("prerm")]
    [InlineData("postrm")]
    public void Debian_maintainer_scripts_are_posix_shell_with_unix_line_endings(string script)
    {
        string text = File.ReadAllText(Repo.Path("releases", "linux", script));
        Assert.StartsWith("#!/bin/sh\n", text);
        Assert.DoesNotContain('\r', text);
    }

    [Fact]
    public void Systemd_unit_starts_the_installed_binary_with_the_configured_arguments()
    {
        string unit = File.ReadAllText(Repo.Path("releases", "linux", "parallel-server.service"));
        Assert.DoesNotContain('\r', unit);
        Assert.Contains("ExecStart=/opt/parallel-server/Parallel.Server $PARALLEL_SERVER_ARGS", unit);
        Assert.Contains("EnvironmentFile=-/etc/default/parallel-server", unit);
        Assert.Contains("DynamicUser=yes", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
    }

    [Fact]
    public void Default_service_arguments_are_accepted_by_the_server()
    {
        string line = File.ReadAllLines(Repo.Path("releases", "linux", "parallel-server.default"))
            .Single(l => l.StartsWith("PARALLEL_SERVER_ARGS="));
        var args = line["PARALLEL_SERVER_ARGS=".Length..].Trim('"').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotNull(Parallel.Server.ServerOptions.Parse(args));
    }

    [Fact]
    public void Release_script_takes_the_version_from_the_client_project()
    {
        string script = File.ReadAllText(Repo.Path("releases", "build-releases.ps1"));
        Assert.StartsWith("#Requires -Version 7.4", script);
        Assert.Contains("ApplicationDisplayVersion", script);
        foreach (var project in new[] { "Parallel.Client", "Parallel.Client.Linux", "Parallel.Server" })
        {
            Assert.Contains($"publish source/{project} ", script);
            Assert.True(File.Exists(Repo.Path("source", project, project + ".csproj")), project);
        }
    }
}
