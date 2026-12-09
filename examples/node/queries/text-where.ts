import { run, expect } from "../scene.ts";
import type { Order, Page } from "../types.ts";

await run("queries/text-where", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  // The same filter written as text; the server parses it. Mixing and with or needs parentheses.
  const paidAndBig = await orders.post<Page<Order>>("_query", {
    where: "status eq paid and total gte 40",
  });
  // #endregion

  expect(paidAndBig.items.map(i => i.document.total), [45, 64], "the paid orders of 40 or more");
});
