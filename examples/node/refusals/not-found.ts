import { run, expect, Refused } from "../scene.ts";

await run("refusals/not-found", async (scene) => {
  const products = scene.box("products");
  const discontinued = scene.box("discontinued");
  let code = "";

  // #region show
  try {
    await discontinued.get("documents/01920000000070008000000000000101");
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "not_found", "a box that does not exist");
});
