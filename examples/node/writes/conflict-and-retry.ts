import { run, url, token, expect } from "../scene.ts";
import type { Product } from "../types.ts";

await run("writes/conflict-and-retry", async (scene) => {
  const kettle = `${url}/v2/${scene.box("products").path}/documents/01920000000070008000000000000104`;
  const headers = { Authorization: `Bearer ${token}`, "Content-Type": "application/json" };
  const read = async () => {
    const response = await fetch(kettle, { headers });
    return { etag: response.headers.get("ETag")!, product: await response.json() as Product };
  };
  const save = (product: Product, etag: string) =>
    fetch(kettle, { method: "PUT", headers: { ...headers, "If-Match": etag }, body: JSON.stringify(product) });

  // Two people read the kettle at the same revision. The first saves.
  const first = await read();
  const second = await read();
  await save({ ...first.product, stock: first.product.stock - 1 }, first.etag);

  // #region show
  // The second save names the revision it read, which is no longer current: it is refused, not applied.
  const refused = await save({ ...second.product, stock: second.product.stock - 2 }, second.etag);
  console.log(`${refused.status} ${(await refused.json() as { code: string }).code}`);   // 409 conflict

  // Read again, apply the change to what is there now, and save with the new revision.
  const current = await read();
  await save({ ...current.product, stock: current.product.stock - 2 }, current.etag);
  // #endregion

  expect(refused.status, 409, "the stale save");
  expect((await read()).product.stock, 12, "the stock after both changes");
});
