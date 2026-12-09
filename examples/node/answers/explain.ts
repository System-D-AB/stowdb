import { run, expect } from "../scene.ts";

await run("answers/explain", async (scene) => {
  const products = scene.box("products");

  // #region show
  const plan = await products.post<{ index: string; strategy: string; plan: string }>("_explain", {
    where: { price: { gte: 50 } },
  });
  console.log(`${plan.index}: ${plan.strategy}, ${plan.plan}`);
  // #endregion

  expect(plan.index, "ix_price", "the index that answers it");
});
