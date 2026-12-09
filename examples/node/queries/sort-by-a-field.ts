import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("queries/sort-by-a-field", async (scene) => {
  const products = scene.box("products");

  // #region show
  const cheapest = await products.post<Page<Product>>("_query", { sort: { price: "asc" }, take: 3 });
  // #endregion

  expect(cheapest.items.map(i => i.document.name), ["Pen", "Stapler", "Mug"], "the three cheapest products");
});
