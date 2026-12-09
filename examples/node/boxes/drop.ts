import { run, call, expect } from "../scene.ts";

await run("boxes/drop", async ({ database }) => {
  // #region show
  await call("DELETE", `dbs/${database}/boxes/orders`);
  const { boxes } = await call<{ boxes: { name: string }[] }>("GET", `dbs/${database}/boxes`);
  // #endregion

  expect(boxes.map(b => b.name).sort(), ["customers", "products"], "the boxes left");
});
