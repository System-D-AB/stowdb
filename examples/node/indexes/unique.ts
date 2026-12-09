import { run, call, expect, Refused } from "../scene.ts";

await run("indexes/unique", async (scene) => {
  await call("POST", `dbs/${scene.database}/boxes`, { name: "coupons" });
  const coupons = scene.box("coupons");
  let code = "";

  // #region show
  await coupons.post("indexes", { name: "ix_code", unique: true, fields: [{ path: "code", type: "string" }] });

  await coupons.post("documents", { code: "WINTER", discount: 0.1 });
  try {
    await coupons.post("documents", { code: "WINTER", discount: 0.2 });
  } catch (e) {
    if (!(e instanceof Refused)) throw e;
    console.log(`${e.error.code}: ${e.error.message}`);
    code = e.error.code;
  }
  // #endregion

  expect(code, "duplicate_value", "a second coupon with the same code");
});
