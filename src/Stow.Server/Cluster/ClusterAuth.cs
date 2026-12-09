using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Stow.Server.Cluster;

/// <summary>
/// Spec 003 R7.1, design § 7.1: node-to-node calls carry
/// <c>Stow-Cluster-Auth: {node}:{unix seconds}:{base64 HMAC-SHA256(secret, method \n path \n time \n SHA-256(body))}</c>,
/// never a user's credential. Refused when the time is more than 30 s from the receiver's, the node is not in the roster,
/// or the HMAC does not match.
/// </summary>
public static class ClusterAuth
{
    public const string Header = "Stow-Cluster-Auth";

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    public static string Sign(string secret, string node, string method, string path, ReadOnlySpan<byte> body, DateTimeOffset now)
    {
        var time = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return $"{node}:{time}:{Mac(secret, method, path, time, body)}";
    }

    /// <summary>The node that signed, or null with the reason it is refused.</summary>
    public static string Verify(
        string header,
        string secret,
        Func<string, bool> inRoster,
        string method,
        string path,
        ReadOnlySpan<byte> body,
        DateTimeOffset now,
        out string refusal)
    {
        refusal = null;
        var parts = header?.Split(':');
        if (parts is not { Length: 3 } || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            refusal = $"the {Header} header is missing or malformed";
            return null;
        }

        if (!inRoster(parts[0]))
        {
            refusal = $"node '{parts[0]}' is not in this cluster's roster";
            return null;
        }

        if ((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Window)
        {
            refusal = $"the signature's time is more than {Window.TotalSeconds:0} s from this node's clock";
            return null;
        }

        var expected = Encoding.ASCII.GetBytes(Mac(secret, method, path, parts[1], body));
        if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(parts[2])))
        {
            refusal = "the signature does not match the cluster secret";
            return null;
        }

        return parts[0];
    }

    private static string Mac(string secret, string method, string path, string time, ReadOnlySpan<byte> body)
    {
        var text = $"{method.ToUpperInvariant()}\n{path}\n{time}\n{Convert.ToHexString(SHA256.HashData(body))}";
        return Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text)));
    }
}
