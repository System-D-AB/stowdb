using Stow.Hosting;
using System;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Stow.Server.Explorer;
using Stow.Server.Hosting;
using Xunit;

namespace Stow.Server.Tests;

public class ExplorerTests
{
    [Fact]
    public void ComputeExplorerOrigin_GeneratesExactOrigin_R5_3_D2()
    {
        var httpOptions = new ExplorerOptions { Host = "127.0.0.1", Port = 5001, Tls = new TlsOptions { Enabled = false } };
        ExplorerEndpoints.ComputeExplorerOrigin(httpOptions).Should().Be("http://127.0.0.1:5001");

        var httpsOptions = new ExplorerOptions { Host = "127.0.0.1", Port = 5443, Tls = new TlsOptions { Enabled = true } };
        ExplorerEndpoints.ComputeExplorerOrigin(httpsOptions).Should().Be("https://127.0.0.1:5443");
    }

    [Fact]
    public void ApplySecurityHeaders_SetsStrictCspAndSecurityHeaders_R5_4_D3()
    {
        var context = new DefaultHttpContext();
        ExplorerEndpoints.ApplySecurityHeaders(context);

        context.Response.Headers.Should().ContainKey("Content-Security-Policy");
        context.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("default-src 'self'");
        context.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("frame-ancestors 'none'");
        context.Response.Headers["X-Frame-Options"].ToString().Should().Be("DENY");
        context.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
    }

    [Fact]
    public void ExplorerOptions_CanBeDisabledAndBindsLoopbackByDefault_R2_5_D4()
    {
        var options = new ExplorerOptions();
        options.Enabled.Should().BeTrue();
        options.IsLoopback.Should().BeTrue();

        options.Enabled = false;
        options.Enabled.Should().BeFalse();
    }
}
