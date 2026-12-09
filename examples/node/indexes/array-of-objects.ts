import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("indexes/array-of-objects", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  // Declared as { "path": "lines[].sku", "type": "string", "isArray": true }: an order is found by any one of its lines.
  const withTeapots = await orders.post<Page<Order>>("_query", {
    where: { "lines[].sku": { contains: "TEA-1" } },
  });
  // #endregion

  expect(withTeapots.items.map(i => i.document.total).sort((a, b) => a - b), [64, 150], "the orders with a teapot");
});
