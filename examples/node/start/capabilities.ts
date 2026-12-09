import { run, call, expect } from "../scene.ts";

await run("start/capabilities", async () => {
  // #region show
  const server = await call<{ server: string; protocol: string }>("GET", "_capabilities");
  console.log(`StowDB ${server.server}, protocol ${server.protocol}`);
  // #endregion

  expect(server.protocol, "v2", "the protocol");
});
