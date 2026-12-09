// Origin: Highway, src/Highway.Server.Host/Configuration/ConfigurationException.cs (spec 002 design § 2).
using System;

namespace Stow.Hosting;

/// <summary>
/// The configuration cannot be used: the file is missing or is not JSON, a key is unknown, a value is of the wrong
/// kind or out of range. The message names the file or the key and says what to give (exit code 2).
/// </summary>
public class ConfigurationException(string message) : Exception(message);

/// <summary>
/// A setting whose value the server refuses, raised by the options themselves: by a host that loaded them from
/// <c>stowdb.json</c>, and by a composition root that built them in code.
/// </summary>
public sealed class ConfigurationValidationException(string message) : ConfigurationException(message);
