// What a TypeScript example runs in (spec 018 design § 2): the server at STOWDB_URL with the token STOWDB_TOKEN, and
// a database of the example's own with the shop of examples/data/shop.json in it. The database is dropped when the
// example ends.
//
// It is plain fetch, about what an application writes for itself: a token in the Authorization header, JSON in and
// out, and a refusal read from the body, never only from the status.

import shop from "../data/shop.json" with { type: "json" };
import type { StowError } from "./types.ts";

export const url = (process.env.STOWDB_URL ?? "http://127.0.0.1:5500").replace(/\/$/, "");
export const token = process.env.STOWDB_TOKEN ?? "stow_admin_admin";

/** A refusal, with the server's error body. */
export class Refused extends Error {
  readonly status: number;
  readonly error: StowError;

  constructor(status: number, error: StowError) {
    super(`${status} ${error.code}: ${error.message}`);
    this.status = status;
    this.error = error;
  }
}

/** Calls StowDB: JSON in, JSON out. A reply that is not 2xx is thrown as `Refused`, with the server's error. */
export async function call<T = unknown>(method: string, path: string, body?: unknown, headers: Record<string, string> = {}): Promise<T> {
  const response = await fetch(`${url}/v2/${path}`, {
    method,
    headers: { Authorization: `Bearer ${token}`, "Content-Type": "application/json", ...headers },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await response.text();
  const json = text.length > 0 ? JSON.parse(text) : undefined;
  if (!response.ok) {
    throw new Refused(response.status, json as StowError);
  }

  return json as T;
}

/** One box of the example's database: `box.post("_query", {...})` is `POST /v2/dbs/{db}/boxes/{box}/_query`. */
export interface Box {
  readonly name: string;
  readonly path: string;
  get<T = unknown>(path: string, headers?: Record<string, string>): Promise<T>;
  post<T = unknown>(path: string, body: unknown, headers?: Record<string, string>): Promise<T>;
  put<T = unknown>(path: string, body: unknown, headers?: Record<string, string>): Promise<T>;
  patch<T = unknown>(path: string, body: unknown, headers?: Record<string, string>): Promise<T>;
  delete<T = unknown>(path: string, headers?: Record<string, string>): Promise<T>;
}

export interface Scene {
  /** The example's own database. */
  readonly database: string;
  /** A box of it: products, customers or orders. */
  box(name: string): Box;
  /** Drops the database. Called by `run`, whatever the outcome. */
  dispose(): Promise<void>;
}

/** Makes the example's database, its boxes and indexes, and seeds the shop. */
export async function scene(example: string, options: { seed?: boolean } = {}): Promise<Scene> {
  const database = `ex-${example.replaceAll("/", "-")}-${crypto.randomUUID().slice(0, 6)}`;
  await call("POST", "dbs", { name: database });

  const box = (name: string): Box => {
    const path = `dbs/${database}/boxes/${name}`;
    const at = (p: string) => (p.length === 0 ? path : `${path}/${p}`);
    return {
      name,
      path,
      get: (p, h) => call("GET", at(p), undefined, h),
      post: (p, b, h) => call("POST", at(p), b, h),
      put: (p, b, h) => call("PUT", at(p), b, h),
      patch: (p, b, h) => call("PATCH", at(p), b, h),
      delete: (p, h) => call("DELETE", at(p), undefined, h),
    };
  };

  if (options.seed !== false) {
    for (const [name, content] of Object.entries(shop.boxes)) {
      await call("POST", `dbs/${database}/boxes`, { name });
      for (const index of content.indexes) {
        await call("POST", `dbs/${database}/boxes/${name}/indexes`, index);
      }

      await call("POST", `dbs/${database}/boxes/${name}/documents/_batch`, { save: content.documents });
    }
  }

  return { database, box, dispose: () => call("DELETE", `dbs/${database}`).then(() => undefined) };
}

/** Fails the example when `actual` is not `expected`, naming both; otherwise prints the answer. */
export function expect<T>(actual: T, expected: T, what = "the answer"): void {
  const a = JSON.stringify(actual);
  const e = JSON.stringify(expected);
  if (a !== e) {
    throw new Error(`${what}: expected ${e}, got ${a}`);
  }

  console.log(`${what}: ${Array.isArray(actual) ? actual.join(", ") : String(actual)}`);
}

/** Runs an example in a scene of its own, drops the scene, and sets the exit code. */
export async function run(example: string, body: (scene: Scene) => Promise<void>, options: { seed?: boolean } = {}): Promise<void> {
  const s = await scene(example, options);
  try {
    await body(s);
  } catch (e) {
    console.error(`FAILED: ${e instanceof Error ? e.message : String(e)}`);
    process.exitCode = 1;
  } finally {
    await s.dispose();
  }
}
