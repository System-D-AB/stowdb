import { run, expect } from "../scene.ts";
import type { Product } from "../types.ts";

await run("documents/save-with-your-own-id", async (scene) => {
  const products = scene.box("products");

  // #region show
  const id = "01920000000070008000000000000901";
  const bowl = { sku: "BWL-1", name: "Bowl", category: "kitchen", price: 14, tags: [], stock: 0 };

  await products.put(`documents/${id}`, bowl);                    // created
  await products.put(`documents/${id}`, { ...bowl, price: 12 });  // replaced

  const saved = await products.get<Product>(`documents/${id}`);
  // #endregion

  expect(saved.price, 12, "the price after the second save");
});
