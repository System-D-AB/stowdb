using Stow.Hosting;
using System;
using FluentAssertions;
using Stow.Server.Hosting;
using Xunit;

namespace Stow.Server.Tests;

public class SecurityPostureTests
{
    [Fact]
    public void NonLoopback_WithoutAdminCredential_ThrowsSecurityPostureException()
    {
        var options = new StowServerOptions
        {
            Api = new EndpointOptions
            {
                Host = "0.0.0.0",
                Port = 5000,
                Tls = new TlsOptions { Enabled = true }
            }
        };

        var act = () => SecurityPosture.Validate(options, hasAdminCredential: false);

        act.Should().Throw<SecurityPostureException>()
            .WithMessage("*R2.2*");
    }

    [Fact]
    public void NonLoopback_WithoutTls_ThrowsSecurityPostureException()
    {
        var options = new StowServerOptions
        {
            Api = new EndpointOptions
            {
                Host = "192.168.1.50",
                Port = 5000,
                Tls = new TlsOptions { Enabled = false }
            }
        };

        var act = () => SecurityPosture.Validate(options, hasAdminCredential: true);

        act.Should().Throw<SecurityPostureException>()
            .WithMessage("*R2.4*");
    }

    [Fact]
    public void ExplorerNonLoopback_WithoutTls_ThrowsSecurityPostureException()
    {
        var options = new StowServerOptions
        {
            Api = new EndpointOptions
            {
                Host = "127.0.0.1",
                Port = 5000
            },
            Explorer = new ExplorerOptions
            {
                Enabled = true,
                Host = "192.168.1.50",
                Port = 5001,
                Tls = new TlsOptions { Enabled = false }
            }
        };

        var act = () => SecurityPosture.Validate(options, hasAdminCredential: true);

        act.Should().Throw<SecurityPostureException>()
            .WithMessage("*R2.4*");
    }

    [Fact]
    public void Loopback_WithoutAdminCredential_PermittedForBootstrap()
    {
        var options = new StowServerOptions
        {
            Api = new EndpointOptions
            {
                Host = "127.0.0.1",
                Port = 5000,
                Tls = new TlsOptions { Enabled = false }
            },
            Explorer = new ExplorerOptions
            {
                Enabled = true,
                Host = "127.0.0.1",
                Port = 5001,
                Tls = new TlsOptions { Enabled = false }
            }
        };

        var act = () => SecurityPosture.Validate(options, hasAdminCredential: false);

        act.Should().NotThrow();
    }

    [Fact]
    public void FormatStartupLog_ContainsPostureDetailsAndBootstrapNotice()
    {
        var options = new StowServerOptions
        {
            Api = new EndpointOptions { Host = "127.0.0.1", Port = 5000 },
            Explorer = new ExplorerOptions { Enabled = true, Host = "127.0.0.1", Port = 5001 }
        };

        var log = SecurityPosture.FormatStartupLog(options, hasAdminCredential: false);

        log.Should().Contain("API Endpoint:       127.0.0.1:5000 (Loopback: True)");
        log.Should().Contain("Explorer Endpoint:  127.0.0.1:5001 (Loopback: True)");
        log.Should().Contain("Bootstrap Mode");
        log.Should().Contain("NOTICE: First run detected");
    }
}
