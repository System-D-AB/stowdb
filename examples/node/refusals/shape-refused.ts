import { run, expect, Refused } from "../scene.ts";

await run("refusals/shape-refused", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // There is no "not equal": a negation would read every other document.
    await products.post("_query", { where: { category: { ne: "office" } } });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "shape_refused", "a negation");
});
