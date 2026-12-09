import { run, call, expect, Refused } from "../scene.ts";

await run("boxes/names-that-are-refused", async ({ database }) => {
  let code = "";

  // #region show
  try {
    await call("POST", `dbs/${database}/boxes`, { name: "_drafts" });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "name_reserved", "a name beginning with '_'");
});
