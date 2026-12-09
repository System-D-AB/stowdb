# 6. Paging and projection

By the end of this page you can read a result of any size page by page, read only the fields you need, and read
documents by id.

## Every page

A query answers one page. When more documents follow, the reply carries `next`: send it back as `after` for the page
after. The last page carries none.

<!-- example: paging/every-page -->
```csharp
// Three products a page. Each page carries the token for the next; there is no page after the last.
string? after = null;
do
{
    var query = products.Query().Take(3);
    var page = await (after is null ? query : query.After(after)).ToPageAsync(ct);
    Console.WriteLine(string.Join(", ", page.Items.Select(p => p.Name)));
    pages.Add(page.Items.Count);
    after = page.ContinuationToken;
}
while (after is not null);
```
```ts
// Three products a page. Each page carries `next` for the one after; the last page carries none.
let after: string | null = null;
do {
  const page: Page<Product> = await products.post("_query", { take: 3, ...(after ? { after } : {}) });
  console.log(page.items.map(i => i.document.name).join(", "));
  sizes.push(page.items.length);
  after = page.next;
} while (after !== null);
```
<!-- /example -->

In C#, `ToListAsync` and `ToAsyncEnumerable` follow the pages for you; `ToPageAsync` reads one, as here.

## A short page is not the end

A page holds at most `take` documents, and at most 10 MB of them (the server's `maxPageBytes`). A page of large
documents can therefore be shorter than `take` while more follow. **Only a missing `next` ends a result**: a loop that
stops at a short page loses documents.

<!-- example: paging/short-page-is-not-the-end -->
```csharp
// Three files of 4 MB. A page holds at most 10 MB of documents, so the first page holds two of them,
// though up to 10 were asked for. The client follows the token, so ToListAsync returns all three.
var all = await files.Query().Take(10).ToListAsync(ct);
```
```ts
// Three files of 4 MB. A page holds at most 10 MB of documents, so the first page holds two of them, though up
// to 10 were asked for. A page shorter than `take` is not the end: only a missing `next` is.
let after: string | null = null;
do {
  const page: Page<StoredFile> = await files.post("_query", { take: 10, ...(after ? { after } : {}) });
  sizes.push(page.items.length);
  names.push(...page.items.map(i => i.document.name));
  after = page.next;
} while (after !== null);
```
<!-- /example -->

The rules are in [STOW-PROTOCOL.md § 5.11, *A page*](../../engineering/STOW-PROTOCOL.md#a-page).

## Only some fields

<!-- example: paging/select -->
```csharp
// Only the fields named are sent back; the others keep their default.
var names = await products.Query()
    .Where(p => p.Category == "kitchen")
    .Select(p => p.Name, p => p.Price)
    .ToListAsync(ct);
```
```ts
// Only the fields named are sent back.
const names = await products.post<Page<Pick<Product, "name" | "price">>>("_query", {
  where: { category: "kitchen" },
  select: ["name", "price"],
});
```
<!-- /example -->

## By id

<!-- example: paging/by-ids -->
```csharp
var picked = await products.Query()
    .ByIds("01920000000070008000000000000103", "01920000000070008000000000000105")
    .ToListAsync(ct);
```
```ts
const picked = await products.post<Page<Product>>("_query", {
  ids: ["01920000000070008000000000000103", "01920000000070008000000000000105"],
});
```
<!-- /example -->

Next: [counting, explaining and aggregating](07-counting-explaining-aggregating.md).
