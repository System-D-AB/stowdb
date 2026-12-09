import { run, call, expect } from "../scene.ts";

await run("start/whoami", async () => {
  // #region show
  const me = await call<{ id: string; grants: Record<string, string> }>("GET", "_whoami");
  console.log(`${me.id}: ${Object.entries(me.grants).map(([db, role]) => `${db} as ${role}`).join(", ")}`);
  // #endregion

  expect(me.grants["*"], "admin", "the development token's role on every database");
});
