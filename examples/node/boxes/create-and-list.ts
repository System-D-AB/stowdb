import { run, call, expect } from "../scene.ts";

await run("boxes/create-and-list", async ({ database }) => {
  const name = `${database}-2`;

  // #region show
  await call("POST", "dbs", { name });
  await call("POST", `dbs/${name}/boxes`, { name: "suppliers" });
  await call("POST", `dbs/${name}/boxes`, { name: "deliveries" });

  const { boxes } = await call<{ boxes: { name: string }[] }>("GET", `dbs/${name}/boxes`);
  // #endregion

  try {
    expect(boxes.map(b => b.name).sort(), ["deliveries", "suppliers"], "the boxes");
  } finally {
    await call("DELETE", `dbs/${name}`);
  }
});
