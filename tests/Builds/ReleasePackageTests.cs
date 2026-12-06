using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Parallel.Tests.Infrastructure;

namespace Parallel.Tests;

/// <summary>
/// Checks the packages in releases/ (built by releases/build-releases.ps1): names, checksums and
/// what is inside each .exe, .deb and .apk. Rebuild the releases after changing the version.
/// </summary>
public partial class ReleasePackageTests
{
    private static string Releases => Repo.Path("releases");

    private static string Version =>
        XDocument.Load(Repo.Path("source", "Parallel.Client", "Parallel.Client.csproj"))
            .Descendants("ApplicationDisplayVersion").First().Value;

    private static IEnumerable<string> Packages() =>
        Directory.EnumerateFiles(Releases).Where(f => f.EndsWith(".exe") || f.EndsWith(".deb") || f.EndsWith(".apk"));

    public static TheoryData<string> ExpectedPackages()
    {
        var data = new TheoryData<string>();
        foreach (var arch in new[] { "x64", "arm64" })
        {
            data.Add($"parallel-windows-client-{Version}-{arch}.exe");
            data.Add($"parallel-windows-server-{Version}-{arch}.exe");
        }
        foreach (var arch in new[] { "amd64", "arm64" })
        {
            data.Add($"parallel-linux-client-{Version}-{arch}.deb");
            data.Add($"parallel-linux-server-{Version}-{arch}.deb");
        }
        data.Add($"parallel-android-client-{Version}.apk");
        return data;
    }

    [Theory]
    [MemberData(nameof(ExpectedPackages))]
    public void Package_exists_for_the_current_version(string name) =>
        Assert.True(File.Exists(Path.Combine(Releases, name)), $"{name} is missing: run releases/build-releases.ps1");

    [GeneratedRegex(@"^parallel-(windows-(client|server)-\d+(\.\d+)+-(x64|arm64)\.exe|linux-(client|server)-\d+(\.\d+)+-(amd64|arm64)\.deb|android-client-\d+(\.\d+)+\.apk)$")]
    private static partial Regex PackageName();

    [Fact]
    public void Releases_folder_holds_only_packages_and_their_sources()
    {
        var allowed = new[] { "readme.md", "build-releases.ps1", "SHA256SUMS.txt" };
        foreach (var file in Directory.EnumerateFiles(Releases).Select(Path.GetFileName))
            Assert.True(allowed.Contains(file) || PackageName().IsMatch(file!), $"unexpected file {file}");
        // android/ holds the private signing key: it is git-ignored, so a fresh clone does not have it.
        var folders = Directory.EnumerateDirectories(Releases).Select(Path.GetFileName).ToList();
        Assert.Subset(new HashSet<string?> { "android", "linux", "windows" }, folders.ToHashSet());
        Assert.Contains("linux", folders);
        Assert.Contains("windows", folders);
    }

    [Fact]
    public void Checksums_list_every_package_and_match()
    {
        var lines = File.ReadAllText(Path.Combine(Releases, "SHA256SUMS.txt"));
        Assert.DoesNotContain('\r', lines);   // sha256sum -c on Linux needs LF

        var sums = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split("  ", 2))
            .ToDictionary(p => p[1], p => p[0]);
        Assert.Equal(Packages().Select(Path.GetFileName).Order(), sums.Keys.Order());

        foreach (var (name, expected) in sums)
        {
            using var stream = File.OpenRead(Path.Combine(Releases, name));
            Assert.Equal(expected, Convert.ToHexStringLower(SHA256.HashData(stream)));
        }
    }

    // ---------- Windows installers ----------

    [Theory]
    [InlineData("client", "x64")]
    [InlineData("client", "arm64")]
    [InlineData("server", "x64")]
    [InlineData("server", "arm64")]
    public void Windows_installer_is_a_self_extracting_executable(string app, string arch)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Releases, $"parallel-windows-{app}-{Version}-{arch}.exe"));
        Assert.Equal("MZ", Encoding.ASCII.GetString(bytes, 0, 2));
        int pe = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0x3C));
        Assert.Equal("PE\0\0", Encoding.ASCII.GetString(bytes, pe, 4));
        Assert.True(bytes.AsSpan().IndexOf("MSCF"u8) > 0, "the installer carries its cabinet");
        Assert.True(bytes.Length > 1_000_000, "the installer carries the application");
    }

    // ---------- Linux packages ----------

    private sealed record ArMember(string Name, byte[] Data);

    private static List<ArMember> ReadAr(byte[] bytes)
    {
        Assert.Equal("!<arch>\n", Encoding.ASCII.GetString(bytes, 0, 8));
        var members = new List<ArMember>();
        int pos = 8;
        while (pos < bytes.Length)
        {
            string header = Encoding.ASCII.GetString(bytes, pos, 60);
            Assert.Equal("`\n", header[58..60]);
            string name = header[..16].Trim().TrimEnd('/');
            int size = int.Parse(header[48..58].Trim());
            members.Add(new ArMember(name, bytes.AsSpan(pos + 60, size).ToArray()));
            pos += 60 + size + (size & 1);
        }
        return members;
    }

    private sealed record TarFile(string Name, TarEntryType Type, UnixFileMode Mode, int Uid, int Gid, string LinkName, byte[] Data);

    private static Dictionary<string, TarFile> ReadTarGz(byte[] gz)
    {
        var files = new Dictionary<string, TarFile>();
        using var reader = new TarReader(new GZipStream(new MemoryStream(gz), CompressionMode.Decompress));
        while (reader.GetNextEntry() is { } e)
        {
            var data = new MemoryStream();
            e.DataStream?.CopyTo(data);
            string name = e.Name.StartsWith("./") ? e.Name[2..] : e.Name.TrimStart('/');
            files[name.TrimEnd('/')] = new TarFile(name, e.EntryType, e.Mode, e.Uid, e.Gid, e.LinkName, data.ToArray());
        }
        return files;
    }

    private static (List<ArMember> Ar, Dictionary<string, TarFile> Control, Dictionary<string, TarFile> Data) OpenDeb(string app, string arch)
    {
        var ar = ReadAr(File.ReadAllBytes(Path.Combine(Releases, $"parallel-linux-{app}-{Version}-{arch}.deb")));
        return (ar, ReadTarGz(ar.Single(m => m.Name == "control.tar.gz").Data), ReadTarGz(ar.Single(m => m.Name == "data.tar.gz").Data));
    }

    [Theory]
    [InlineData("amd64", 0x3E)]   // EM_X86_64
    [InlineData("arm64", 0xB7)]   // EM_AARCH64
    public void Debian_package_is_well_formed(string arch, int elfMachine)
    {
        var (ar, control, data) = OpenDeb("server", arch);

        Assert.Equal(["debian-binary", "control.tar.gz", "data.tar.gz"], ar.Select(m => m.Name));
        Assert.Equal("2.0\n", Encoding.ASCII.GetString(ar[0].Data));

        foreach (var f in control.Values.Concat(data.Values))
            Assert.True(f.Uid == 0 && f.Gid == 0, $"{f.Name} must be owned by root");

        var server = data["opt/parallel-server/Parallel.Server"];
        Assert.Equal((UnixFileMode)Convert.ToInt32("755", 8), server.Mode);
        Assert.Equal("\x7F" + "ELF", Encoding.ASCII.GetString(server.Data, 0, 4));
        Assert.Equal(elfMachine, BinaryPrimitives.ReadUInt16LittleEndian(server.Data.AsSpan(18)));

        var link = data["usr/bin/parallel-server"];
        Assert.Equal(TarEntryType.SymbolicLink, link.Type);
        Assert.Equal("/opt/parallel-server/Parallel.Server", link.LinkName);

        Assert.Equal(File.ReadAllText(Repo.Path("releases", "linux", "parallel-server.service")),
            Encoding.UTF8.GetString(data["usr/lib/systemd/system/parallel-server.service"].Data));
        Assert.True(data.ContainsKey("etc/default/parallel-server"));
    }

    [Theory]
    [InlineData("amd64")]
    [InlineData("arm64")]
    public void Debian_control_files_describe_the_package(string arch)
    {
        var (_, control, data) = OpenDeb("server", arch);
        string text = Encoding.UTF8.GetString(control["control"].Data);
        var fields = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith(' ')).Select(l => l.Split(": ", 2)).ToDictionary(p => p[0], p => p[1]);

        Assert.Equal("parallel-server", fields["Package"]);
        Assert.Equal(Version, fields["Version"]);
        Assert.Equal(arch, fields["Architecture"]);
        Assert.Contains("libc6", fields["Depends"]);
        Assert.Contains("Maintainer", fields.Keys);
        long payload = data.Values.Where(f => f.Type == TarEntryType.RegularFile).Sum(f => (long)f.Data.Length);
        Assert.InRange(long.Parse(fields["Installed-Size"]), payload / 1024, payload / 1024 + data.Count + 1);

        Assert.Equal("/etc/default/parallel-server", Encoding.ASCII.GetString(control["conffiles"].Data).Trim());

        foreach (var script in new[] { "postinst", "prerm", "postrm" })
        {
            Assert.Equal((UnixFileMode)Convert.ToInt32("755", 8), control[script].Mode);
            Assert.DoesNotContain((byte)'\r', control[script].Data);
        }

        // md5sums lists every regular file of the payload with its correct hash.
        var md5 = Encoding.ASCII.GetString(control["md5sums"].Data).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split("  ", 2)).ToDictionary(p => p[1], p => p[0]);
        var regular = data.Where(kv => kv.Value.Type == TarEntryType.RegularFile).ToList();
        Assert.Equal(regular.Select(kv => kv.Key).Order(), md5.Keys.Order());
        foreach (var (name, file) in regular)
            Assert.Equal(md5[name], Convert.ToHexStringLower(MD5.HashData(file.Data)));
    }

    // ---------- Linux client packages ----------

    [Theory]
    [InlineData("amd64", 0x3E)]
    [InlineData("arm64", 0xB7)]
    public void Linux_client_package_is_well_formed(string arch, int elfMachine)
    {
        var (ar, control, data) = OpenDeb("client", arch);

        Assert.Equal(["debian-binary", "control.tar.gz", "data.tar.gz"], ar.Select(m => m.Name));
        foreach (var f in control.Values.Concat(data.Values))
            Assert.True(f.Uid == 0 && f.Gid == 0, $"{f.Name} must be owned by root");

        var client = data["opt/parallel-client/Parallel.Client"];
        Assert.Equal((UnixFileMode)Convert.ToInt32("755", 8), client.Mode);
        Assert.Equal("\x7F" + "ELF", Encoding.ASCII.GetString(client.Data, 0, 4));
        Assert.Equal(elfMachine, BinaryPrimitives.ReadUInt16LittleEndian(client.Data.AsSpan(18)));
        Assert.True(data.ContainsKey("opt/parallel-client/libSkiaSharp.so"), "the client carries its native renderer");

        var link = data["usr/bin/parallel-client"];
        Assert.Equal(TarEntryType.SymbolicLink, link.Type);
        Assert.Equal("/opt/parallel-client/Parallel.Client", link.LinkName);

        Assert.Equal(File.ReadAllText(Repo.Path("releases", "linux", "parallel-client.desktop")),
            Encoding.UTF8.GetString(data["usr/share/applications/parallel-client.desktop"].Data));
        Assert.True(data.ContainsKey("usr/share/icons/hicolor/scalable/apps/parallel-client.svg"));
    }

    [Theory]
    [InlineData("amd64")]
    [InlineData("arm64")]
    public void Linux_client_control_file_lists_the_media_dependencies(string arch)
    {
        var (_, control, data) = OpenDeb("client", arch);
        var fields = Encoding.UTF8.GetString(control["control"].Data).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith(' ')).Select(l => l.Split(": ", 2)).ToDictionary(p => p[0], p => p[1]);

        Assert.Equal("parallel-client", fields["Package"]);
        Assert.Equal(Version, fields["Version"]);
        Assert.Equal(arch, fields["Architecture"]);
        foreach (var dependency in new[] { "libc6", "libx11-6", "libpulse0", "libgstreamer1.0-0", "gstreamer1.0-pipewire" })
            Assert.Contains(dependency, fields["Depends"]);
        Assert.Contains("xdg-desktop-portal", fields["Recommends"]);

        var md5 = Encoding.ASCII.GetString(control["md5sums"].Data).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split("  ", 2)).ToDictionary(p => p[1], p => p[0]);
        var regular = data.Where(kv => kv.Value.Type == TarEntryType.RegularFile).ToList();
        Assert.Equal(regular.Select(kv => kv.Key).Order(), md5.Keys.Order());
        foreach (var (name, file) in regular)
            Assert.Equal(md5[name], Convert.ToHexStringLower(MD5.HashData(file.Data)));
    }

    // ---------- Android package ----------

    [Fact]
    public void Android_package_is_a_signed_apk()
    {
        string path = Path.Combine(Releases, $"parallel-android-client-{Version}.apk");
        using (var zip = ZipFile.OpenRead(path))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("AndroidManifest.xml", names);
            Assert.Contains(names, n => n.StartsWith("classes") && n.EndsWith(".dex"));
            Assert.Contains(names, n => n.StartsWith("lib/") && n.EndsWith("/libSkiaSharp.so"));
        }

        // APK Signature Scheme v2+: a signing block sits right before the zip central directory.
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.AsSpan().LastIndexOf("APK Sig Block 42"u8) > 0, "the APK is signed with scheme v2 or later");
    }
}
