import { run, expect, Refused } from "../scene.ts";

await run("refusals/index-required", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    await products.post("_query", { where: { name: "Mug" } });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "index_required", "a query on a field with no index");
});
