import { run, expect, Refused } from "../scene.ts";

await run("refusals/wrong-direction", async (scene) => {
  const products = scene.box("products");
  let code = "";

  // #region show
  try {
    // ix_price is ascending; a descending sort needs an index declared descending.
    await products.post("_query", { sort: { price: "desc" } });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.remedy ?? e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "wrong_direction", "a descending sort on an ascending index");
});
