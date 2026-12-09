import { run, expect, Refused } from "../scene.ts";

await run("refusals/already-exists", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // Insert never overwrites: a document whose id exists is refused. A PUT would replace it.
    await products.post("documents", { id: "01920000000070008000000000000101", sku: "MUG-2", name: "Mug" });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "already_exists", "inserting an id that exists");
});
