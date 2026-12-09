import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/guid", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  // A Guid field: any spelling of the id finds it, 32 hex or with dashes.
  const adasOrders = await orders.post<Page<Order>>("_query", {
    where: { customerId: "01920000-0000-7000-8000-000000000201" },
  });
  // #endregion

  expect(adasOrders.items.map(i => i.document.total), [25, 45], "Ada's orders");
});
