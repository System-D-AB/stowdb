import { run, expect } from "../scene.ts";
import type { Customer, Page } from "../types.ts";

await run("queries/exists", async (scene) => {
  const customers = scene.box("customers");

  // #region show
  const withPhone = await customers.post<Page<Customer>>("_query", {
    where: { phone: { exists: true } },
  });
  // #endregion

  expect(withPhone.items.map(i => i.document.name), ["Ada Lovelace", "Edsger Dijkstra"], "the customers with a phone");
});
