import { run, expect } from "../scene.ts";

interface BatchResult { id: string; success: boolean; errorCode?: string }

await run("documents/batch", async (scene) => {
  const products = scene.box("products");

  // #region show
  const { insert } = await products.post<{ insert: BatchResult[] }>("documents/_batch", {
    insert: [
      { sku: "SPN-1", name: "Spoon", category: "kitchen", price: 2, tags: [], stock: 0 },
      { sku: "FRK-1", name: "Fork", category: "kitchen", price: 2, tags: [], stock: 0 },
      { sku: "MUG-1", name: "Another mug", category: "kitchen", price: 9, tags: [], stock: 0 },
    ],
  });

  for (const result of insert) {
    console.log(result.success ? `${result.id}: created` : `${result.id}: ${result.errorCode}`);
  }
  // #endregion

  expect(insert.map(r => r.success ? "created" : r.errorCode),
    ["created", "created", "duplicate_value"], "one result per document; a batch is not a transaction");
});
