import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/in", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  const notPaid = await orders.post<Page<Order>>("_query", {
    where: { status: { in: ["open", "shipped"] } },
  });
  // #endregion

  expect(notPaid.items.map(i => i.document.total), [25, 120, 150, 9.9, 37.5], "the open and shipped orders");
});
