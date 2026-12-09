import { run, expect } from "../scene.ts";
import type { Customer, Page } from "../types.ts";

await run("queries/nested-path", async (scene) => {
  const customers = scene.box("customers");

  // #region show
  const londoners = await customers.post<Page<Customer>>("_query", { where: { "home.city": "London" } });
  // #endregion

  expect(londoners.items.map(i => i.document.name), ["Ada Lovelace"], "the customers in London");
});
