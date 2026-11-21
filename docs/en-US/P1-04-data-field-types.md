# Logical Data Field Types

[简体中文](../zh-CN/P1-04-数据字段类型.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer
**Document nature:** Reusable logical data-type definition
**Applicability:** Data-table definitions, API models, and other documents that describe data across implementations

This document defines logical field types independent of a particular database, programming language, or ORM. They are abstractions for architecture and interface design, comparable to pseudocode or an intermediate representation. They are not an SQL type list for any database.

Projects must map logical types to their actual language, database, and serialization formats, and document precision, range, time-zone, nullability, and compatibility constraints. An implementation mapping must not change the meaning of a logical type.

## Revision history

| Version | Date | Change | Reason |
| --- | --- | --- | --- |
| v1.0 | 2026-11-10 | Initial version | — |
| v1.1 | 2026-11-12 | Add `guid` to the type list; add the array notation `{type}[]` | Identifiers were written as `string(format=uuid)`, which describes text that holds a UUID rather than a UUID itself; arrays had no notation |

## Type layers

```text
P1 logical type
    ↓
Project or language type mapping
    ↓
Database, runtime, or wire type
```

For example, `int64` may map to a language's 64-bit integer, a database integer type, or a number or string in an API serialization format. The target environment determines that mapping; this P1 definition does not.

## Type list

| Type | Meaning | Constraints that must be stated |
| --- | --- | --- |
| `bool` | Exactly two logical values: true and false. | Wire representation, and whether omission or null is allowed. |
| `int8` | Signed 8-bit integer. | Minimum, maximum, and whether the implementation supports the range. |
| `int16` | Signed 16-bit integer. | Minimum, maximum, and whether the implementation supports the range. |
| `int32` | Signed 32-bit integer. | Minimum, maximum, and whether the implementation supports the range. |
| `int64` | Signed 64-bit integer. | Minimum, maximum, and cross-language transport precision strategy. |
| `float32` | 32-bit single-precision floating point. | Precision, rounding, special values, and whether monetary use is allowed. |
| `float64` | 64-bit double-precision floating point. | Precision, rounding, special values, and whether monetary use is allowed. |
| `string` | Variable-length text. | Maximum length, encoding, normalization, empty-string policy, and sensitive-data rules. |
| `decimal` | Exact decimal with declared precision and scale. | Integer digits, fractional digits, rounding, and overflow; format `{integer digits},{fractional digits}`. |
| `date` | Calendar date without a time or time zone. | Calendar system, format, and valid range. |
| `datetime` | Date-and-time representation without an implied semantic. | Whether it is an instant, whether it includes a time zone, and its precision. Do not infer semantics from the name alone. |
| `timestamp` | A timestamp representing a globally consistent instant. | Unit, epoch, range, precision, and negative-value handling. Seconds, milliseconds, and microseconds must not be mixed. |
| `duration` | A length of time, not an instant. | Unit, precision, negative values, and overflow behavior. |
| `guid` | A 128-bit globally unique identifier (UUID). It is its own type, not text: `string(format=uuid)` would mean text that happens to hold a UUID. | Generation method (for example random or time-ordered), wire representation (usually the canonical 36-character text), and storage representation (usually native 16-byte binary). |
| `json` | A structured JSON value: object, array, string, number, boolean, or null. | Structure, size, field constraints, omission versus null, and numeric precision. |
| `binary` | Opaque binary data. | Size limit, encoding, media type, transport, and storage method. |

## Arrays

Append `[]` to any type to denote an array of that type, for example `guid[]` or `string[]`. A field that uses an array states the maximum number of items, whether duplicates are allowed, and whether order is significant.

## Time-type principles

Determine the business meaning before selecting an implementation:

- Use UTC semantics consistently for a globally consistent instant. Database storage must represent the same UTC instant and must not mix local times with unspecified time zones.
- Use `date` for a calendar date; do not replace it with a truncated timestamp.
- For local time or recurring schedules, record the time zone or regional rules. Convert to a UTC instant only under explicit regional rules.
- Use `duration` for elapsed time; do not substitute an instant type.
- External interfaces must standardize time format, unit, precision, and UTC representation, and state the wire format in the API definition.

The UTC requirement defines the semantics of an instant. It does not require a timestamp database column or prescribe whether JSON uses a number or text. Database column types, internal storage, and wire representation are defined by implementation and API standards respectively. Unix timestamps may be an implementation choice, but their unit, epoch, and range must be explicit.

## Null, omission, and defaults

A logical type does not decide whether a field is nullable. A field definition should separately state:

- Whether the field may be omitted;
- Whether it may be `null`;
- Whether an empty string, empty array, or zero has special meaning;
- Whether omission triggers a default;
- Whether database storage and API serialization use different rules.

## Implementation mapping principles

- Database-specific types may appear only as implementation mappings or examples; they are not entries in the logical type list.
- If a language or database range is narrower than the logical type, record the limitation or reject the mapping.
- Business data requiring exact calculations should not use floating point without an explicit assessment.
- `json` may use a target database's JSON capability; a binary-optimized representation is an implementation decision.
- Every precision, time-zone, encoding, or range conversion should have tests and compatibility notes.
