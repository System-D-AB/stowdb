import { run, expect } from "../scene.ts";

await run("answers/distinct", async (scene) => {
  const products = scene.box("products");

  // #region show
  const { values } = await products.post<{ values: string[] }>("_aggregate", { distinct: "category" });
  // #endregion

  expect(values, ["home", "kitchen", "office"], "the categories");
});
