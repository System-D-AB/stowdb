import { run, call, expect } from "../scene.ts";
import type { Page } from "../types.ts";

interface StoredFile { name: string; content: string }

await run("paging/short-page-is-not-the-end", async (scene) => {
  await call("POST", `dbs/${scene.database}/boxes`, { name: "files" });
  const files = scene.box("files");
  const fourMegabytes = "x".repeat(4 * 1024 * 1024);
  for (const name of ["a", "b", "c"]) {
    await files.post("documents", { name, content: fourMegabytes });
  }

  const sizes: number[] = [];
  const names: string[] = [];

  // #region show
  // Three files of 4 MB. A page holds at most 10 MB of documents, so the first page holds two of them, though up
  // to 10 were asked for. A page shorter than `take` is not the end: only a missing `next` is.
  let after: string | null = null;
  do {
    const page: Page<StoredFile> = await files.post("_query", { take: 10, ...(after ? { after } : {}) });
    sizes.push(page.items.length);
    names.push(...page.items.map(i => i.document.name));
    after = page.next;
  } while (after !== null);
  // #endregion

  expect(sizes, [2, 1], "the pages' sizes");
  expect(names, ["a", "b", "c"], "every file");
});
