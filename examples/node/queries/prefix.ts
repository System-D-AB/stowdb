import { run, expect } from "../scene.ts";
import type { Customer, Page } from "../types.ts";

await run("queries/prefix", async (scene) => {
  const customers = scene.box("customers");

  // #region show
  const startingWithA = await customers.post<Page<Customer>>("_query", {
    where: { email: { prefix: "a" } },
  });
  // #endregion

  expect(startingWithA.items.map(i => i.document.email), ["ada@example.com", "alan@example.com"], "the emails beginning with 'a'");
});
