import { run, expect, Refused } from "../scene.ts";

await run("refusals/payload-too-large", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // A batch holds at most 1,000 operations; send more in several batches.
    const many = Array.from({ length: 1001 }, (_, n) => ({ sku: `BULK-${n}`, name: "Bulk" }));
    await products.post("documents/_batch", { insert: many });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "payload_too_large", "a batch of 1,001 documents");
});
