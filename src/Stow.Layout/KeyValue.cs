namespace Stow.Layout;

/// <summary>One entry yielded by <see cref="IOrderedStore.ScanAsync"/>.</summary>
public sealed record KeyValue(byte[] Key, byte[] Value);
