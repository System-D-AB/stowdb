using System;

namespace Stow.Server.Hosting;

/// <summary>
/// Structural marker for verified, operational hosted background services in Stow.Server (Spec 021 B4).
/// Any hosted service registered in the server must carry this attribute to prove it is an active,
/// non-stub implementation rather than an empty delay loop.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class OperationalHostedServiceAttribute : Attribute
{
}
