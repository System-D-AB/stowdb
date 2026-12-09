import { run, expect, Refused } from "../scene.ts";

await run("refusals/duplicate-operation", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // One batch may not write one id twice: the order of the two writes would be undefined.
    const id = "01920000000070008000000000000999";
    await products.post("documents/_batch", {
      save: [{ id, sku: "X-1", name: "First" }, { id, sku: "X-1", name: "Second" }],
    });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "duplicate_operation", "two writes of one id in one batch");
});
