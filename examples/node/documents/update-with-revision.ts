import { run, url, token, expect } from "../scene.ts";
import type { Product } from "../types.ts";

await run("documents/update-with-revision", async (scene) => {
  const lamp = `${url}/v2/${scene.box("products").path}/documents/01920000000070008000000000000103`;
  const headers = { Authorization: `Bearer ${token}`, "Content-Type": "application/json" };

  // #region show
  const read = await fetch(lamp, { headers });
  const etag = read.headers.get("ETag")!;          // the revision, as the server sent it
  const product = await read.json() as Product;

  // Saved only if nobody changed the lamp since it was read: If-Match is the condition.
  const updated = await fetch(lamp, {
    method: "PUT",
    headers: { ...headers, "If-Match": etag },
    body: JSON.stringify({ ...product, stock: product.stock - 1 }),
  });
  console.log(`${updated.status}: revision ${etag} -> ${updated.headers.get("ETag")}`);
  // #endregion

  expect(updated.status, 200, "the update's status");
  expect(updated.headers.get("ETag"), `"${Number(JSON.parse(etag)) + 1}"`, "the revision after the update");
});
