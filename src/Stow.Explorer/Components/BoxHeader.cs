namespace Stow.Explorer.Components;

public sealed record BoxHeader(string Db, string Box, string IdType, string View, string RefreshHref, int? IndexCount);
