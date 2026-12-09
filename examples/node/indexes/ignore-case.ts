import { run, expect } from "../scene.ts";
import type { Customer, Page } from "../types.ts";

await run("indexes/ignore-case", async (scene) => {
  const customers = scene.box("customers");

  // #region show
  // Declared with "ignoreCase": true, so a query in any case finds the email.
  const found = await customers.post<Page<Customer>>("_query", { where: { email: "ADA@Example.COM" } });
  // #endregion

  expect(found.items.map(i => i.document.name), ["Ada Lovelace"], "the customer, whatever the case");
});
