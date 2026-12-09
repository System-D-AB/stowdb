using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Stow.Hosting;

namespace Stow.Server.Hosting;

/// <summary>
/// Applies <see cref="TlsOptions"/> to a Kestrel listener. The options live in <c>Stow.Hosting</c>, which takes no
/// web host (spec 002 A1), so the one thing that needs Kestrel lives here.
/// </summary>
public static class TlsListen
{
    public static void Apply(this TlsOptions tls, ListenOptions listenOptions)
    {
        if (!tls.Enabled)
            return;

        if (tls.Certificate != null)
        {
            listenOptions.UseHttps(tls.Certificate);
        }
        else if (!string.IsNullOrWhiteSpace(tls.CertificatePath))
        {
            var cert = string.IsNullOrEmpty(tls.CertificatePassword)
                ? X509CertificateLoader.LoadPkcs12FromFile(tls.CertificatePath, null)
                : X509CertificateLoader.LoadPkcs12FromFile(tls.CertificatePath, tls.CertificatePassword);
            listenOptions.UseHttps(cert);
        }
        else
        {
            listenOptions.UseHttps();
        }
    }
}
