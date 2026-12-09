import { run, expect } from "../scene.ts";
import type { Page, Product } from "../types.ts";

await run("paging/every-page", async (scene) => {
  const products = scene.box("products");
  const sizes: number[] = [];

  // #region show
  // Three products a page. Each page carries `next` for the one after; the last page carries none.
  let after: string | null = null;
  do {
    const page: Page<Product> = await products.post("_query", { take: 3, ...(after ? { after } : {}) });
    console.log(page.items.map(i => i.document.name).join(", "));
    sizes.push(page.items.length);
    after = page.next;
  } while (after !== null);
  // #endregion

  expect(sizes, [3, 3, 2], "the pages' sizes");
});
