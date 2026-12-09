import { run, expect, Refused } from "../scene.ts";

await run("refusals/invalid-parameter", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // Mixing and with or needs parentheses; the refusal says where, by position.
    await products.post("_query", { where: "category eq office or category eq home and price gte 10" });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "invalid_parameter", "and and or mixed without parentheses");
});
