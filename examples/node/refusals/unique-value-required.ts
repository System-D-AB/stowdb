import { run, expect, Refused } from "../scene.ts";

await run("refusals/unique-value-required", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // sku has a unique index, and a unique field must have a value: absent or null is refused.
    await products.post("documents", { name: "No sku" });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "unique_value_required", "a document with no value for a unique field");
});
