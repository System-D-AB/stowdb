namespace Stow.Layout;

/// <summary>
/// Half-open bounds of an ordered scan, <c>[Lower, Upper)</c>. Null on either
/// side means that side is open. Spec 205 builds these from encoded keys;
/// spec 206 iterates them.
/// </summary>
public sealed record KeyRange(byte[]? Lower, byte[]? Upper);
