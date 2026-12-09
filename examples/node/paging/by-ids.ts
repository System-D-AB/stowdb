import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("paging/by-ids", async (scene) => {
  const products = scene.box("products");

  // #region show
  const picked = await products.post<Page<Product>>("_query", {
    ids: ["01920000000070008000000000000103", "01920000000070008000000000000105"],
  });
  // #endregion

  expect(picked.items.map(i => i.document.name), ["Lamp", "Pen"], "the products by id");
});
