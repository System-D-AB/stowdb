# 010 — Design

> Requirements: [`requirements.md`](requirements.md). Two halves: the client's serializer, conventions and id
> mapping (§§ 2–6), and the id rule on the server and in storage (§§ 7–8). Each half is testable on its own; the
> client half lands first, against today's server, because it needs only the id spelling `id`, which the server
> already accepts.

## 1. The rule in one place

```
C# member ──► StowTypeMap<T> ──► wire name, representation, id role
                   ▲                   │
   [StowField] > [JsonPropertyName] > naming convention
   [StowId] / Id · [StowIgnore] / [JsonIgnore] · enum convention · fixed rules (R4.5)
                                       │
         ┌──────────────┬──────────────┼──────────────┬───────────────┐
     documents        where          sort        select/aggregate    patch
   (JsonTypeInfo)  (visitor)       (OrderBy)        (paths)        (PatchBuilder)
```

- **`StowTypeMap<T>`** (new, `Stow.Client.Mapping`) is the resolved model of a type: per member, its wire name, its
  type map if it is an object, whether it is ignored, and whether it is the id.
- **It is built from the same `JsonTypeInfo` the serializer uses,** after the client's modifiers have run. A name
  cannot be one thing in a document and another in a query, because both read it here.

## 2. The serializer (R4)

`StowSerializer` (internal) builds the client's one `JsonSerializerOptions` when the client is constructed:

```csharp
var resolver = (options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())   // a source-generated context, or reflection
    .WithAddedModifier(StowModifiers.Names(conventions.Naming))                   // R3.1
    .WithAddedModifier(StowModifiers.Id)                                          // R2.1–R2.3
    .WithAddedModifier(StowModifiers.Ignore);                                     // R3.3
var json = new JsonSerializerOptions
{
    TypeInfoResolver = resolver,
    PropertyNamingPolicy = null,                 // names come from the modifier, not a policy (R3.1)
    PropertyNameCaseInsensitive = false,         // R4.6
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,   // R4.5: null written (V24)
    NumberHandling = JsonNumberHandling.Strict,  // NaN/Infinity refused; numbers never read from strings
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,   // V10: the payload is free
};
json.Converters.Add(new GuidConverter());                // 32-hex out; any UUID spelling in
json.Converters.Add(new UtcDateTimeConverter());         // Z out; Unspecified refused (StowSerializationException)
json.Converters.Add(conventions.Enums.CreateConverter()); // names as declared, or numbers
foreach (var c in options.Converters) json.Converters.Add(c);   // the application's value types (R4.3)
json.MakeReadOnly();
```

- **Fixed converters come before the application's.** `System.Text.Json` uses the first converter that handles a
  type, so a converter the application adds for `Guid` or `DateTime` cannot replace the fixed one. Adding one is
  refused at construction, naming the type, so the attempt is visible.
- **Already correct by default in `System.Text.Json`:** `DateOnly`, `TimeOnly`, `TimeSpan` and `byte[]` (R4.5), and
  `DateTimeOffset`, which keeps its offset. A test pins each.
- **The enum converter** is `JsonStringEnumConverter` with **no naming policy** (R4.4) for the name convention, and
  none for the number convention.
- **`StowSerializationException`** (a `StowClientException`) is raised for a value a fixed rule refuses. It names the
  type, the property path and the rule, for example *"Order.PlacedAt is a DateTime of kind Unspecified; set its kind,
  or use DateTimeOffset"*.

## 3. Conventions (R4.2)

```csharp
public sealed class StowConventions
{
    public INamingConvention Naming { get; set; } = NamingConventions.CamelCase;
    public IEnumConvention Enums { get; set; } = EnumConventions.Name;
}
public interface INamingConvention { string Name(string memberName); }
public interface IEnumConvention { JsonConverter CreateConverter(); }
// built in: NamingConventions.CamelCase, NamingConventions.AsDeclared; EnumConventions.Name, EnumConventions.Number
```

- **`StowClientOptions.Conventions`** holds them. `StowClientOptions.JsonSerializerOptions` is removed, and
  `Converters` and `TypeInfoResolver` remain (R4.1, R4.3).
- **An application's own naming convention** (snake_case, for example) implements `INamingConvention`.
- **Conventions are per client.** Two clients with different conventions over one database would write different
  names. That is the application's choice, and `client.md` says so.

## 4. Names (R3)

`StowModifiers.Names(naming)` runs for every `JsonTypeInfo` of kind `Object`. For each `JsonPropertyInfo`:

```csharp
var member = (MemberInfo)property.AttributeProvider;
property.Name =
      member.GetCustomAttribute<StowFieldAttribute>()?.Name
   ?? member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
   ?? naming.Name(member.Name);
```

- **The id property is renamed `id` by the id modifier, after this one** (R2.3). `[StowField]` on the id property is
  refused, because the id's name is fixed.
- **`StowTypeMap<T>`** walks `json.GetTypeInfo(typeof(T))` and records each property's `Name` against its
  `MemberInfo`, descending into object-typed properties. Collections record their element map, so that
  `o.Tags.Contains(x)` and `p.Items[].Sku` can be named.
- **`StowExpressionVisitor<T>`, `OrderBy`, `Select(Expression…)`, the aggregates and `PatchBuilder<T>`** resolve
  member chains through the map. A member the map does not have (ignored, or not serialised) is refused before
  sending (R3.3). `Select(params string[])` takes wire paths as given.
- **Query values (R4.7)** are serialised through the client's options, with the member's declared type, not the
  value's runtime type. That undoes the compiler's enum-to-int conversion in `o.Role == Role.Admin`: the visitor sees
  the `Convert` node and evaluates the constant as `Role`.
- **The analyzer gains `STOW005`:** `[StowField]` and `[JsonPropertyName]` on one property with different names
  (R3.4).

## 5. The id in the client (R2)

`StowModifiers.Id` and a rewritten `IdAccessor<T>`:

- **Finding the id:** the property marked `[StowId]`, else the property named exactly `Id`. Two candidates, or a
  type other than `Guid` or `string`, raise `StowMappingException` (a `StowClientException`) when `ModelMetadata<T>`
  is first built. `STOW004` reports the same at build time. A type with no candidate is an **id-less type** (R2.5).
- **Writing:** the modifier renames the id property to `id` and attaches `IdConverter`, which writes a `Guid` or a
  string as canonical 32-hex text. Before serialising, `IdAccessor.Prepare(document)`:
  - fills an empty id with `Guid.CreateVersion7()`;
  - parses and validates a supplied one (version 7, RFC variant), refusing it with `StowMappingException` naming the
    property and value;
  - writes the canonical value back into a string property.
- **Reading:** the canonical text becomes a `Guid` or a string.
- **Id-less types:**
  - `InsertAsync` sends no id and reads the generated one from the response body (`{"id","revision","outcome"}`)
    into the receipt;
  - `SaveManyAsync` reads ids from the batch items;
  - `StowPage<T>` items become `StowItem<T>(StowId Id, long Revision, T Document)`; `ToListAsync` keeps returning
    `T`;
  - `IDocumentBox<T>.SaveAsync(StowId id, T document, long? expectedRevision = null)` is added for any type;
  - for a type with an id property, the existing `SaveAsync(T document)` stays.
- **`StowId`** becomes a readonly struct over a `Guid`:
  - `From(Guid)` and `Parse(string)` validate version 7, `TryParse` is added, and the implicit conversions from
    `Guid` and `string` validate;
  - `ToString()` gives the canonical 32-hex form;
  - `IsGuid`, `IsLong`, `IsString`, `AsLong` and `AsString` are removed.

## 6. Values the client refuses before sending

| Value | Refusal |
|---|---|
| a supplied id that is not a UUIDv7 | `StowMappingException`, naming the property and value |
| a `DateTime` of kind `Unspecified` | `StowSerializationException`, naming the path |
| NaN or an infinity | `StowSerializationException` (`System.Text.Json` `Strict`, wrapped with the path) |
| a query or patch on an ignored member | `NotSupportedException` (the visitor) / `ArgumentException` (the patch builder), naming the member |

## 7. The id on the server (R1)

| Place | Change |
|---|---|
| `Stow.Server/Protocol/DocumentId.cs` | One parser: any standard UUID spelling → `Guid`. Refuses a non-UUID and a version other than 7 with `InvalidParameterException`, with R1.2's remedy. The `Long` and `String` branches are deleted |
| `Stow.Server/Protocol/DocumentIdentity.cs` | The id property is exactly `id`. A top-level property equal to `id` ignoring case, but not `id`, is refused (R1.3). An added id is written as `"id"`. The canonicalisation stays |
| `DocumentEndpoints.cs`, `BatchEndpoints.cs` | Read the id from `"id"` only. Generate `Guid.CreateVersion7()` when absent; the same parser when present |
| `AdminEndpoints.cs` | Stow_box creation reads `name` only. A body with `idType` is refused as an unknown field (`400 invalid_parameter`), so a caller relying on it learns at once. `_export` and `_import` drop the id type |
| `Stow.Engine` | `IdType` and `BoxCreateOptions.StringIdLength` are deleted. `BoxInfo` loses `IdType` and `StringIdLength`. `StowId` (the engine's copy) becomes a UUID value like the client's |
| `Stow.Layout` (`CatalogStore`, `StowCatalog`, `DocumentIds`) | `CatalogStore.LayoutVersion` rises from 3 to 4. A store written earlier is refused on open by the existing check (`CatalogConflictException`: *"written with layout v3; this build reads v4 … start with an empty data directory"*). The stow_box record drops its id-type and string-length fields. Keys keep the 16-byte UUID encoding (R1.5) |
| `Stow.Storage.Crystal/CrystalDatabase.cs` | The id `FieldSpec` is always `Guid`; the `Long` and `String` cases are deleted |

`engineering/storage.md` § 3 and § 4 and `engineering/query-operations.md` § 3 lose the `Long` and `String` rules.

## 8. The protocol (R5)

- **§ 1 *Document ids on the wire*** becomes one rule: the id is a JSON string named `id`, holding a UUIDv7.
  - Accepted in any standard spelling; returned as 32 lowercase hex characters.
  - Generated when absent; refused when not a UUIDv7.
  - Another spelling of the property name is refused.
- **A new subsection, *Document representation*,** states the forms a client writes:
  - `null` as a value;
  - instants as ISO-8601 with `Z` or an offset;
  - calendar dates and times of day as `yyyy-MM-dd` / `HH:mm:ss[.fffffff]` strings;
  - UUIDs as text;
  - numbers as JSON numbers.

  It says the server enforces the id now, and the indexed forms by a later spec.
- **§ 2:** `POST /v2/dbs/{db}/boxes` reads "Create stow_box". **§ 5:** the stow_box shapes lose `idType`.
- The conformance tables are re-parsed: no row is added or removed, so both directions hold.

## 9. Tests (R8)

- **`tests/Stow.Client.Tests/Conventions/`:**
  - `NamingMatrixTests` (R8.2): every case writes a document, reads `…/raw`, and runs a query, a sort, a `Select` and
    a patch on the same member. It asserts one name throughout;
  - `IdMappingTests`: `Id`/`[StowId]`, `Guid`/`string`, id-less, refused types, v4 refused, spellings canonicalised
    and written back, N2's case;
  - `FixedRuleTests`: each R4.5 row, including the refusals;
  - `ConventionTests`: as-declared naming, enum numbers, an application converter, a source-generated context.
- **`tests/Stow.Http.Conformance`:** `IdRuleTests`: generated, v4 refused, braced and upper-case canonicalised,
  `"Id"` refused, `idType` refused on creation. `ClientTypeAgreementTests` (008) loses its `IdType` test and gains the
  id rule.
- **The corpus and fixtures** that create `Long` or `String` stow_boxes change to UUIDv7 stow_boxes, and their ids
  to UUIDv7s. Tests whose only subject was `Long` or `String` ids are deleted (V68). Each deletion is listed in
  `tasks.md`.

## 10. What this design deliberately does not do

- **It does not change how indexed values are checked on the server** (`guid` as a type, offsets, string
  strictness). The protocol states the forms; enforcement is the next server spec.
- **It does not add natural keys.** A SKU or an email is a field with a unique index (V48).
- **It does not keep `Long` or `String` ids** behind a switch (V68, V71).
- **It does not let an application replace the serializer's options.** That is the route by which every rule
  disappears today.

## 11. Risks

- **The test churn is large** (42 test files name an id type). The corpus change is mechanical and goes first, with
  the solution green before the id code changes.
- **The sample seeds with a plain `HttpClient`, and the Explorer reads `IdType`.** Both are changed in the same
  task as the type's removal.
- **An application that relied on `{TypeName}Id` or `[Key]` as its id** now gets an id-less type and a server id.
  The analyzer's `STOW004` reports a property named `{TypeName}Id` on a type without `Id` or `[StowId]`, suggesting
  `[StowId]`.
