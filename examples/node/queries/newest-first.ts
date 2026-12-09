import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/newest-first", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  // Ids are UUIDv7, ordered by the time they were made: sorting by id descending is newest first, with no index.
  const latest = await orders.post<Page<Order>>("_query", { sort: { id: "desc" }, take: 3 });
  // #endregion

  expect(latest.items.map(i => i.document.total), [37.5, 64, 9.9], "the three newest orders");
});
