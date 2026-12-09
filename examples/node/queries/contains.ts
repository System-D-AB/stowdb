import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("queries/contains", async (scene) => {
  const products = scene.box("products");

  // #region show
  const eco = await products.post<Page<Product>>("_query", { where: { tags: { contains: "eco" } } });
  // #endregion

  expect(eco.items.map(i => i.document.name), ["Notebook", "Pen"], "the products tagged eco");
});
