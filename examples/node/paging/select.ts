import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("paging/select", async (scene) => {
  const products = scene.box("products");

  // #region show
  // Only the fields named are sent back.
  const names = await products.post<Page<Pick<Product, "name" | "price">>>("_query", {
    where: { category: "kitchen" },
    select: ["name", "price"],
  });
  // #endregion

  expect(names.items.map(i => JSON.stringify(i.document)),
    ['{"name":"Mug","price":12.5}', '{"name":"Kettle","price":60}', '{"name":"Teapot","price":32}'],
    "the kitchen products, two fields each");
});
