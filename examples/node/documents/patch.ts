import { run, expect } from "../scene.ts";
import type { Product } from "../types.ts";

await run("documents/patch", async (scene) => {
  const products = scene.box("products");
  const mug = "01920000000070008000000000000101";

  // #region show
  await products.patch(`documents/${mug}`, {
    set: { price: 11 },
    addToSet: { tags: ["sale"] },
  });

  const patched = await products.get<Product>(`documents/${mug}`);
  // #endregion

  expect(patched.price, 11, "the new price");
  expect(patched.tags, ["ceramic", "gift", "sale"], "the tags");
});
