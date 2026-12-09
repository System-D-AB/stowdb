import { run, expect } from "../scene.ts";

await run("answers/group-by", async (scene) => {
  const orders = scene.box("orders");

  // #region show
  const { groups } = await orders.post<{ groups: { key: string; count: number }[] }>("_aggregate", { groupBy: "status" });
  for (const group of groups) {
    console.log(`${group.key}: ${group.count}`);
  }
  // #endregion

  expect(groups.map(g => `${g.key} ${g.count}`), ["open 3", "paid 3", "shipped 2"], "the orders by status");
});
