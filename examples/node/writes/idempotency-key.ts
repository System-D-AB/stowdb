import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("writes/idempotency-key", async (scene) => {
  const products = scene.box("products");

  // #region show
  // A write that timed out may or may not have been applied. Send it again with the same key, and the server
  // applies it once: the second request is answered from the first, not written again.
  const key = crypto.randomUUID();
  const cup = { sku: "CUP-9", name: "Cup", category: "kitchen", price: 7, tags: [], stock: 1 };

  await products.post("documents", cup, { "Idempotency-Key": key });
  await products.post("documents", cup, { "Idempotency-Key": key });   // the retry

  const cups = await products.post<Page<Product>>("_query", { where: { sku: "CUP-9" } });
  console.log(`${cups.items.length} cup`);
  // #endregion

  expect(cups.items.length, 1, "one write, applied once");
});
