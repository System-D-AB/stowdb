import { run, expect } from "../scene.ts";

interface Queryable { fields: { path: string; type: string; supportedOperators: string[] }[] }

await run("indexes/queryable", async (scene) => {
  const products = scene.box("products");

  // #region show
  const { fields } = await products.get<Queryable>("_queryable");
  for (const field of fields) {
    console.log(`${field.path} (${field.type}): ${field.supportedOperators.join(", ")}`);
  }
  // #endregion

  expect(fields.map(f => f.path).sort(), ["category", "id", "price", "sku", "tags"], "the fields a query may name");
});
