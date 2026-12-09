import { run, expect } from "../scene.ts";
import type { Product, Receipt } from "../types.ts";

await run("documents/insert-and-read", async (scene) => {
  const products = scene.box("products");

  // #region show
  const receipt = await products.post<Receipt>("documents",
    { sku: "CUP-1", name: "Cup", category: "kitchen", price: 7.5, tags: ["ceramic"], stock: 0 });

  const cup = await products.get<Product>(`documents/${receipt.id}`);
  console.log(`${receipt.id}: ${cup.name}, revision ${receipt.revision}`);
  // #endregion

  expect(cup.name, "Cup", "the document read back");
  expect(Number(receipt.revision), 1, "its revision");
  expect(receipt.id.length, 32, "the id's length, 32 hex characters");
});
