using System.Net;
using Parallel.Server;

namespace Parallel.Tests;

/// <summary>Command-line parsing of the server (Program.cs prints the usage text when Parse returns null).</summary>
public class ServerOptionsTests
{
    [Fact]
    public void No_arguments_give_the_defaults()
    {
        var o = ServerOptions.Parse([])!;
        Assert.Equal(5050, o.Port);
        Assert.Equal(IPAddress.Any, o.BindAddress);
        Assert.Equal(4, o.MaxActiveSpeakers);
        Assert.Equal(TimeSpan.FromSeconds(30), o.IdleTimeout);
        Assert.Equal(TimeSpan.FromSeconds(20), o.WriteTimeout);
    }

    [Fact]
    public void All_options_are_parsed()
    {
        var o = ServerOptions.Parse(["--port", "6000", "--bind", "127.0.0.1", "--speakers", "2"])!;
        Assert.Equal((6000, IPAddress.Loopback, 2), (o.Port, o.BindAddress, o.MaxActiveSpeakers));
    }

    [Fact]
    public void Options_can_come_in_any_order()
    {
        var o = ServerOptions.Parse(["--speakers", "8", "--port", "0"])!;
        Assert.Equal((0, 8), (o.Port, o.MaxActiveSpeakers));
    }

    [Fact]
    public void IPv6_bind_address_is_accepted() =>
        Assert.Equal(IPAddress.IPv6Any, ServerOptions.Parse(["--bind", "::"])!.BindAddress);

    [Fact]
    public void Linux_service_default_arguments_are_valid()
    {
        // releases/linux/parallel-server.default ships PARALLEL_SERVER_ARGS="--port 5050 --speakers 4".
        var o = ServerOptions.Parse(["--port", "5050", "--speakers", "4"])!;
        Assert.Equal((5050, 4), (o.Port, o.MaxActiveSpeakers));
    }

    [Theory]
    [InlineData("--port", "65536")]
    [InlineData("--port", "-1")]
    [InlineData("--port", "abc")]
    [InlineData("--port")]
    [InlineData("--speakers", "0")]
    [InlineData("--speakers", "-3")]
    [InlineData("--bind", "not-an-ip")]
    [InlineData("--unknown")]
    [InlineData("5050")]
    [InlineData("--help")]
    public void Invalid_arguments_return_null(params string[] args) => Assert.Null(ServerOptions.Parse(args));
}
