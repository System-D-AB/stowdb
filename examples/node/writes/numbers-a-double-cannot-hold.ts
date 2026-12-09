import { run, url, token, call, expect } from "../scene.ts";

await run("writes/numbers-a-double-cannot-hold", async (scene) => {
  await call("POST", `dbs/${scene.database}/boxes`, { name: "ledger" });
  const entry = `${url}/v2/dbs/${scene.database}/boxes/ledger/documents/01920000000070008000000000000501`;
  const headers = { Authorization: `Bearer ${token}`, "Content-Type": "application/json" };

  // An amount written by another application, with more digits than a JavaScript number holds. StowDB keeps it
  // exactly as it was written.
  await fetch(entry, { method: "PUT", headers, body: '{"account":"savings","amount":12345678901234567.89}' });

  // #region show
  const text = await (await fetch(entry, { headers })).text();

  // JSON.parse turns every number into a double, and this one changes without an error:
  const naive = JSON.parse(text) as { amount: number };
  console.log(naive.amount);   // 12345678901234568

  // Node 22 hands a reviver the number's exact text. Keep the numbers a double cannot hold as strings:
  const exact = JSON.parse(text, (key, value, context?: { source?: string }) =>
    typeof value === "number" && context?.source !== undefined && String(value) !== context.source
      ? context.source
      : value) as { amount: number | string };
  console.log(exact.amount);   // "12345678901234567.89"
  // #endregion

  expect([String(naive.amount), String(exact.amount)], ["12345678901234568", "12345678901234567.89"], "the amount, parsed twice");
});
