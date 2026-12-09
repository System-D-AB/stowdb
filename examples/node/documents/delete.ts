import { run, expect, Refused } from "../scene.ts";

await run("documents/delete", async (scene) => {
  const products = scene.box("products");
  const stapler = "01920000000070008000000000000108";
  let code = "";

  // #region show
  await products.delete(`documents/${stapler}`);

  try {
    await products.get(`documents/${stapler}`);
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(e.error.code);   // not_found
    code = e.error.code;
  }
  // #endregion

  expect(code, "not_found", "reading it back");
});
