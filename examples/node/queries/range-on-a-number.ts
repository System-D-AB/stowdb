import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("queries/range-on-a-number", async (scene) => {
  const products = scene.box("products");

  // #region show
  const affordable = await products.post<Page<Product>>("_query", {
    where: { price: { gte: 10, lt: 50 } },
  });
  // #endregion

  expect(affordable.items.map(i => i.document.name), ["Mug", "Notebook", "Lamp", "Teapot"], "the products from 10 to under 50");
});
