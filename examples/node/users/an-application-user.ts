import { run, call, url, expect } from "../scene.ts";
import type { Receipt } from "../types.ts";

await run("users/an-application-user", async (scene) => {
  const shop = scene.database;
  const id = `shop-app-${crypto.randomUUID().slice(0, 6)}`;

  // #region show
  // An application runs as its own user, with a role on its own database, never with the admin token.
  const user = await call<{ token: string }>("POST", "_users", { id, secret: "a-long-random-secret" });
  await call("POST", "_grants", { id, database: shop, role: "writer" });

  const app = { Authorization: `Bearer ${user.token}`, "Content-Type": "application/json" };
  const response = await fetch(`${url}/v2/dbs/${shop}/boxes/orders/documents`, {
    method: "POST", headers: app, body: JSON.stringify({ status: "open", total: 5 }),
  });
  const receipt = await response.json() as Receipt;
  // #endregion

  try {
    expect(receipt.outcome, "created", "the application's write");
  } finally {
    await call("DELETE", `_users/${id}`);
  }
});
