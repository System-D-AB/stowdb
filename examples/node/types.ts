// The shapes of StowDB's replies, as engineering/STOW-PROTOCOL.md defines them, and of the examples' shop
// (examples/data/shop.json). They are the examples' own; an application writes its own, or uses a client library.

/** One document of a page: its id, its revision, and the document as it was stored. */
export interface Item<T> {
  id: string;
  revision: number;
  document: T;
}

/** A `_query` reply (§ 5.11, "A page"). `next` is present only when another document follows. */
export interface Page<T> {
  items: Item<T>[];
  hasMore: boolean;
  next: string | null;
}

/** A refusal (§ 3): a stable code, a message, and often the field and the remedy that names the fix. */
export interface StowError {
  code: string;
  message: string;
  field?: string;
  remedy?: string;
  position?: number;
  token?: string;
}

/** A write's receipt: the id (given or assigned) and the new revision. */
export interface Receipt {
  id: string;
  revision: string | number;
  outcome: "created" | "updated" | "deleted";
}

export interface Product {
  id: string;
  sku: string;
  name: string;
  category: string;
  price: number;
  tags: string[];
  stock: number;
}

export interface Customer {
  id: string;
  name: string;
  email: string;
  tier: "basic" | "silver" | "gold";
  phone?: string;
  home: { city: string };
  joinedAt: string;
}

export interface Order {
  id: string;
  customerId: string;
  status: "open" | "paid" | "shipped";
  total: number;
  placedAt: string;
  lines: { sku: string; quantity: number }[];
}
