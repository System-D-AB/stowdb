# The StowDB guide

How to use StowDB, from C# and from TypeScript, one task a page. Every example is a program that runs against a real
server in StowDB's test suite, so the code you read here is code that works.

| Page | You will be able to | Read first |
|---|---|---|
| [1. Start](01-start.md) | run a server and make your first calls | |
| [2. Databases and boxes](02-databases-and-boxes.md) | create, list and drop databases and boxes | 1 |
| [3. Documents](03-documents.md) | insert, read, replace, update, patch, delete, in batches | 2 |
| [4. Indexes](04-indexes.md) | declare the indexes your queries need | 3 |
| [5. Queries](05-queries.md) | write every query StowDB answers | 4 |
| [6. Paging and projection](06-paging-and-projection.md) | read results of any size, and only the fields you need | 5 |
| [7. Counting, explaining, aggregating](07-counting-explaining-aggregating.md) | count, explain, group, list and bound values | 5 |
| [8. When StowDB says no](08-when-stowdb-says-no.md) | recognise each refusal, and fix it | 5 |
| [9. Writes that are safe](09-writes-that-are-safe.md) | never overwrite, never apply twice, keep numbers exact | 3 |
| [10. Users and tokens](10-users-and-tokens.md) | give an application its own user and role | 2 |

**The examples** are in [`examples/dotnet`](../../examples/dotnet/Stow.Examples) (C#, on the .NET client) and
[`examples/node`](../../examples/node) (TypeScript, on Node 22.6 or later, with `fetch` and nothing else). Page 1 says
how to run them.

**What StowDB will not do,** and what to do instead:

- **A query on a field with no index** is refused, naming the index to declare. Declare it.
- **Joins across boxes** do not exist. Keep what is read together in one document, or read the second box by id.
- **Transactions across documents** do not exist. Each document's write is atomic; a batch answers one result per
  document, and a revision guards each one.
- **Negation** ("not equal") is refused. Ask for the values you want, or for a missing field with `exists false`.

The reference behind every page is [the HTTP API](../../engineering/STOW-PROTOCOL.md), and what a query means is
[the algebra](../../engineering/algebra.md). Operating a server is [the operator's guide](../../engineering/distribution/server-README.md).
