import { run, expect } from "../scene.ts";
import type { Customer, Page } from "../types.ts";

await run("queries/range-on-a-timestamp", async (scene) => {
  const customers = scene.box("customers");

  // #region show
  const recent = await customers.post<Page<Customer>>("_query", {
    where: { joinedAt: { gte: "2026-03-01T00:00:00Z" } },
  });
  // #endregion

  expect(recent.items.map(i => i.document.name), ["Grace Hopper", "Edsger Dijkstra", "Barbara Liskov"], "the customers who joined from March");
});
