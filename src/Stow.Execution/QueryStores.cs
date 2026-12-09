using Stow.Layout;

namespace Stow.Execution;

/// <summary>
/// The three families of one query. The caller builds them from one snapshot
/// (206 B5). The executor does not open a second one.
/// </summary>
public sealed class QueryStores
{
    public QueryStores(IOrderedStore index, IOrderedStore documents, IOrderedStore largeDocuments)
    {
        Index = index ?? throw new System.ArgumentNullException(nameof(index));
        Documents = documents ?? throw new System.ArgumentNullException(nameof(documents));
        LargeDocuments = largeDocuments ?? throw new System.ArgumentNullException(nameof(largeDocuments));
    }

    public IOrderedStore Index { get; }

    public IOrderedStore Documents { get; }

    public IOrderedStore LargeDocuments { get; }
}
