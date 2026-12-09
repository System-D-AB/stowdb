import { run, expect } from "../scene.ts";

await run("answers/min-and-max", async (scene) => {
  const products = scene.box("products");

  // #region show
  const cheapest = await products.post<{ value: number }>("_aggregate", { min: "price" });
  const dearest = await products.post<{ value: number }>("_aggregate", { max: "price" });
  console.log(`prices from ${cheapest.value} to ${dearest.value}`);
  // #endregion

  expect([cheapest.value, dearest.value], [3.2, 120], "the lowest and highest price");
});
