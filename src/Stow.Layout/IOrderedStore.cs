using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Stow.Layout;

/// <summary>
/// Ordered key-value store. <see cref="ScanAsync"/> returns
/// <see cref="IAsyncEnumerable{T}"/> so a caller can stop at <c>take</c> and the
/// iterator stops with it. A materialised list would make that inexpressible.
/// </summary>
public interface IOrderedStore
{
    ValueTask<byte[]?> GetAsync(ReadOnlyMemory<byte> key, CancellationToken cancellationToken);

    IAsyncEnumerable<KeyValue> ScanAsync(KeyRange range, bool forward, CancellationToken cancellationToken);
}
