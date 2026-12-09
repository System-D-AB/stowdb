import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/all-and-any", async (scene) => {
  const orders = scene.box("orders");
  const ada = "01920000000070008000000000000201";

  // #region show
  const openAndBigOrAda = await orders.post<Page<Order>>("_query", {
    where: {
      all: [
        { status: "open" },
        { any: [{ total: { gte: 100 } }, { customerId: ada }] },
      ],
    },
  });
  // #endregion

  expect(openAndBigOrAda.items.map(i => i.document.total), [25, 150], "the open orders that are big, or Ada's");
});
