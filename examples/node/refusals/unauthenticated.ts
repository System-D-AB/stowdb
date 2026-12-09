import { run, url, expect } from "../scene.ts";

await run("refusals/unauthenticated", async () => {
  // #region show
  const response = await fetch(`${url}/v2/_whoami`, { headers: { Authorization: "Bearer stow_nobody_wrongsecret" } });
  const error = await response.json() as { code: string; message: string };
  console.log(`${response.status} ${error.code}: ${error.message}`);
  // #endregion

  expect([response.status, error.code], [401, "unauthenticated"], "a token the server does not know");
});
