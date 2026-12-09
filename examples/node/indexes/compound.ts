import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("indexes/compound", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  // Declared once, in examples/data/shop.json:
  // { "name": "ix_status_newest", "direction": "desc",
  //   "fields": [ { "path": "status", "type": "string" }, { "path": "placedAt", "type": "timestamp" } ] }
  // One index over both fields answers "this status, newest first".
  const newestOpen = await orders.post<Page<Order>>("_query", {
    where: { status: "open" },
    sort: { placedAt: "desc" },
  });
  // #endregion

  expect(newestOpen.items.map(i => i.document.total), [9.9, 150, 25], "the open orders' totals, newest first");
});
