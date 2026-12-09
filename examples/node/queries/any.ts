import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/any", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  const bigOrPaid = await orders.post<Page<Order>>("_query", {
    where: { any: [{ total: { gte: 100 } }, { status: "paid" }] },
  });
  // #endregion

  expect(bigOrPaid.items.map(i => i.document.total), [45, 120, 150, 21.2, 64], "the orders of 100 or more, or paid");
});
