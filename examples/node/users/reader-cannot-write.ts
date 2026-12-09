import { run, call, url, expect } from "../scene.ts";

await run("users/reader-cannot-write", async (scene) => {
  const shop = scene.database;
  const id = `report-${crypto.randomUUID().slice(0, 6)}`;

  // #region show
  const user = await call<{ token: string }>("POST", "_users", { id, secret: "another-long-random-secret" });
  await call("POST", "_grants", { id, database: shop, role: "reader" });

  const reports = { Authorization: `Bearer ${user.token}`, "Content-Type": "application/json" };
  const orders = `${url}/v2/dbs/${shop}/boxes/orders`;
  const count = await (await fetch(`${orders}/_count`, {           // reading is allowed
    method: "POST", headers: reports, body: JSON.stringify({ where: { status: "open" } }),
  })).json() as { count: number };
  const write = await fetch(`${orders}/documents`, {
    method: "POST", headers: reports, body: JSON.stringify({ status: "open", total: 1 }),
  });
  console.log(`${count.count} open orders; writing: ${write.status}`);
  // #endregion

  try {
    expect([count.count, write.status], [3, 403], "a reader's read and write");
  } finally {
    await call("DELETE", `_users/${id}`);
  }
});
