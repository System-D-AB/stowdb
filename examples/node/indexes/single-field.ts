import { run, call, expect } from "../scene.ts";
import type { Page } from "../types.ts";

interface Review { id?: string; sku: string; rating: number }

await run("indexes/single-field", async (scene) => {
  const shop = scene.database;
  const reviews = scene.box("reviews");

  // #region show
  await call("POST", `dbs/${shop}/boxes`, { name: "reviews" });
  await reviews.post("indexes", {
    name: "ix_rating",
    kind: "range",
    fields: [{ path: "rating", type: "number" }],
  });

  await reviews.post("documents/_batch", {
    insert: [
      { sku: "MUG-1", rating: 5 },
      { sku: "MUG-1", rating: 2 },
      { sku: "LAMP-1", rating: 4 },
    ],
  });

  const good = await reviews.post<Page<Review>>("_query", { where: { rating: { gte: 4 } } });
  // #endregion

  expect(good.items.map(i => i.document.rating).sort(), [4, 5], "the ratings of 4 or more");
});
