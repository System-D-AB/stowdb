import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/several-fields", async (scene) => {
  const orders = scene.box("orders");
  const alan = "01920000000070008000000000000202";

  // #region show
  const alansPaid = await orders.post<Page<Order>>("_query", {
    where: { status: "paid", customerId: alan },
  });
  // #endregion

  expect(alansPaid.items.map(i => i.document.total), [64], "Alan's paid orders");
});
