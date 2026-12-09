import { run, expect } from "../scene.ts";

await run("answers/count", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  // relation is "eq" when the count is exact, "gte" when the server stopped counting at its bound.
  const paid = await orders.post<{ count: number; relation: "eq" | "gte" }>("_count", { where: { status: "paid" } });
  console.log(`${paid.count} paid orders${paid.relation === "eq" ? "" : " or more"}`);
  // #endregion

  expect([paid.count, paid.relation], [3, "eq"], "the count");
});
