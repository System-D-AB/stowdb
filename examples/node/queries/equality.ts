import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("queries/equality", async (scene) => {
  const products = scene.box("products");

  // #region show
  const office = await products.post<Page<Product>>("_query", { where: { category: "office" } });
  // #endregion

  expect(office.items.map(i => i.document.name), ["Notebook", "Pen", "Stapler"], "the office products");
});
