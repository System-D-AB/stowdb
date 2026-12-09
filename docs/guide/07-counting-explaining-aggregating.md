# 7. Counting, explaining, aggregating

By the end of this page you can count documents, see how a query will be answered before running it, and group, list
and bound a field's values.

## Count

A count says whether it is exact. The server stops counting at its bound (10,000 by default) and then answers a lower
bound, so a count never reads more than it promised to.

<!-- example: answers/count -->
```csharp
var paid = await orders.Query().Where(o => o.Status == "paid").CountAsync(ct);
Console.WriteLine($"{paid.Count} paid orders{(paid.IsExact ? "" : " or more")}");
```
```ts
// relation is "eq" when the count is exact, "gte" when the server stopped counting at its bound.
const paid = await orders.post<{ count: number; relation: "eq" | "gte" }>("_count", { where: { status: "paid" } });
console.log(`${paid.count} paid orders${paid.relation === "eq" ? "" : " or more"}`);
```
<!-- /example -->

## Explain

`_explain` names the index that answers a query and the plan, without running it.

<!-- example: answers/explain -->
```csharp
var plan = await products.Query()
    .Where(p => p.Price >= 50m)
    .ExplainAsync(ct);
Console.WriteLine($"{plan.Index}: {plan.Strategy}, {plan.Plan}");
```
```ts
const plan = await products.post<{ index: string; strategy: string; plan: string }>("_explain", {
  where: { price: { gte: 50 } },
});
console.log(`${plan.index}: ${plan.strategy}, ${plan.plan}`);
```
<!-- /example -->

## Group by a field

<!-- example: answers/group-by -->
```csharp
var byStatus = await orders.Query().GroupByAsync(o => o.Status, ct);
foreach (var group in byStatus)
{
    Console.WriteLine($"{group.Key}: {group.Count}");
}
```
```ts
const { groups } = await orders.post<{ groups: { key: string; count: number }[] }>("_aggregate", { groupBy: "status" });
for (const group of groups) {
  console.log(`${group.key}: ${group.count}`);
}
```
<!-- /example -->

## The distinct values of a field

<!-- example: answers/distinct -->
```csharp
var categories = await products.Query().DistinctAsync(p => p.Category, ct);
```
```ts
const { values } = await products.post<{ values: string[] }>("_aggregate", { distinct: "category" });
```
<!-- /example -->

## The lowest and highest value

<!-- example: answers/min-and-max -->
```csharp
var cheapest = await products.Query().MinAsync(p => p.Price, ct);
var dearest = await products.Query().MaxAsync(p => p.Price, ct);
Console.WriteLine($"prices from {cheapest} to {dearest}");
```
```ts
const cheapest = await products.post<{ value: number }>("_aggregate", { min: "price" });
const dearest = await products.post<{ value: number }>("_aggregate", { max: "price" });
console.log(`prices from ${cheapest.value} to ${dearest.value}`);
```
<!-- /example -->

Aggregates are answered from indexes, exactly, or refused (`broad_aggregate`) when they would read too much. The rules
are in [STOW-PROTOCOL.md § 5.13](../../engineering/STOW-PROTOCOL.md#513-aggregates--_aggregate).

Next: [when StowDB says no](08-when-stowdb-says-no.md).
