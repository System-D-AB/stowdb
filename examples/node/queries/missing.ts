import { run, expect } from "../scene.ts";
import type { Customer, Page } from "../types.ts";

await run("queries/missing", async (scene) => {
  const customers = scene.box("customers");

  // #region show
  // A field that is absent from the document. (A field present with the value null exists.)
  const noPhone = await customers.post<Page<Customer>>("_query", {
    where: { phone: { exists: false } },
  });
  // #endregion

  expect(noPhone.items.map(i => i.document.name), ["Alan Turing", "Grace Hopper", "Barbara Liskov"], "the customers with no phone");
});
