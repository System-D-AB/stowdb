using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Stow.Client.Admin;

namespace Stow.Client;

/// <summary>
/// One database on a connection (spec 014 R2): cheap, sharing its <see cref="Connection"/>, as many as an application
/// needs. Documents are reached through <see cref="Box{T}()"/>; the database's stow_boxes are listed, created and
/// dropped here. A handle does not own its connection and stays valid while the connection lives.
/// </summary>
public interface IStowDatabase
{
    string Name { get; }

    /// <summary>The connection this database is reached through, for the server's own calls (<see cref="StowClient.Admin"/>).</summary>
    StowClient Connection { get; }

    /// <summary>The stow_box a type names with <c>[Box]</c>, in this database.</summary>
    IDocumentBox<T> Box<T>();

    IDocumentBox<T> Box<T>(string boxName);

    Task<StowResult<IReadOnlyList<BoxInfo>>> ListBoxesAsync(CancellationToken ct = default);
    Task<StowResult<string>> CreateBoxAsync(string boxName, CancellationToken ct = default);
    Task<StowResult<string>> DropBoxAsync(string boxName, CancellationToken ct = default);

    /// <summary>
    /// Spec 013 R3: brings this database into agreement with the model. It creates the stow_boxes and indexes the types'
    /// attributes declare and the database lacks, and reports everything else; it never drops or changes an index. A
    /// database that does not exist is reported, never created.
    /// </summary>
    Task<DeclarationReport> DeclareAsync(IEnumerable<System.Type> types, DeclareOptions? options = null, CancellationToken ct = default);

    /// <summary>Declares every <c>[Box]</c> type in <paramref name="assembly"/> (spec 013 R3.1).</summary>
    Task<DeclarationReport> DeclareAsync(System.Reflection.Assembly assembly, DeclareOptions? options = null, CancellationToken ct = default);

    /// <summary>The database as a <c>.stow</c> archive (<c>GET …/_export</c>); needs <c>reader</c>.</summary>
    Task<StowResult<byte[]>> ExportAsync(CancellationToken ct = default);
}
