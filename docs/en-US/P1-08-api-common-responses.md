# API Common Responses

[简体中文](../zh-CN/P1-08-API常见响应.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer
**Document nature:** Reusable API response definition
**Applicability:** JSON APIs adopting this response structure

This document is the common-response generalization of [P1-06-api-model-template.md](P1-06-api-model-template.md) and follows its logical types, wire-field naming, nullability and omission, and implementation-mapping rules. JSON APIs adopting this P1 standard must follow this structure. If protocol or compatibility reasons require a deviation, project-level documentation must state its scope, rationale, and migration strategy; a deviation is an exception to this standard, not an implicitly equivalent alternative. Non-JSON responses follow their media type and protocol semantics and are not required to use a JSON envelope.

## Revision history

| Version | Date | Change | Reason |
| --- | --- | --- | --- |
| v1.0 | 2026-11-10 | Initial version | — |

## Common structure

Except when HTTP prohibits a response body or an endpoint declares a non-JSON media type, responses use this structure:

| Member | Type | Required | Description |
| --- | --- | --- | --- |
| `code` | `int32` | Yes | A general result code equal to the HTTP status code. It indicates broad outcomes such as success, client error, or server error; it does not distinguish the specific business reason. |
| `message` | `string` | Yes | English hint text; its value may be `null` or an empty string. A non-empty error hint may begin with an optional RCODE prefix. This text is not a stable machine interface and its wording is not guaranteed to remain stable. |
| `data` | {Type defined by the response model} | Yes | Response data on success; `null` when there is no data. On errors, it is `null` unless this standard or the endpoint defines structured details. Define object and collection structures according to P1-06; use constrained `any` only for genuinely open data. |

`code` must be a JSON number and must equal the HTTP status code. Clients must not use body `code` as a substitute for the HTTP status line; a mismatch is a protocol error. Member names follow the `snake_case` wire-field rule in P1-06. `message` must not be omitted, but its value may be `null` or an empty string. `data` must not be omitted; use `null` for no data and `[]` for an empty collection. This distinction follows the wire-field omission, null, and default rules in P1-06.

`204 No Content` must not have a response body and therefore does not return these members. Binary downloads, SSE, and other streaming responses use their declared media types and are not wrapped in this JSON structure. If an error occurs before a stream begins, the server may return the JSON error structure defined here.

## RCODE (Response Code)

An RCODE is an optional, stable business response code that identifies a specific response reason in addition to the general `code`. It does not replace the HTTP status code and is not added as a separate response member; it is carried as a prefix in `message`.

The standard prefix format is:

```text
[RCODE:<code>] <English message>
```

Rules:

- The prefix must appear at the beginning of a non-empty `message`. `<code>` is a non-empty, case-sensitive project identifier containing no whitespace or `]` character. A `null` or empty `message` has no RCODE.
- RCODE is optional. Without one, clients handle the response using the HTTP status and general `code`.
- Project P2 documentation maintains the RCODE registry, including identifier, meaning, applicable HTTP status, trigger conditions, and localized friendly text. A published RCODE must not change meaning or be reused.
- Parsing an RCODE is optional upper-layer business behavior, not a requirement of the underlying protocol or every client. An upper-layer application may display the raw `message`, or parse a known RCODE and display a friendly mapped prompt.
- When an upper-layer application uses the RCODE registry to produce a friendly prompt, it normally omits both the prefix and the trailing raw English hint. If trailing text contains dynamic information that the business still needs to display for a particular RCODE, the project must define extraction rules in P2, such as extracting parameters enclosed in single or double quotation marks.
- An unknown or malformed RCODE does not block normal response handling. The upper-layer application may display the raw `message` according to product policy or provide a generic prompt based on `code`; it must not assume a localization mapping exists.
- `message` must not be used for stable machine branching or as an RCODE localization lookup key; RCODE is the optional stable business identifier.

Example:

```json
{
  "code": 404,
  "message": "[RCODE:BS_8134782] letter not found.",
  "data": null
}
```

## `message` values

The `message` member must be present, but its JSON value may be a non-empty string, an empty string, or `null`:

Non-empty string:

```json
{"code": 200, "message": "Success", "data": {"id": 1}}
```

Empty string:

```json
{"code": 200, "message": "", "data": {"id": 1}}
```

`null`:

```json
{"code": 200, "message": null, "data": {"id": 1}}
```

## Successful responses

Successful responses place the returned data in `data`. When a status allows a response body but there is no data to return, `data` is `null`. An empty collection uses `[]`, not `null`.

```json
{
  "code": 200,
  "message": "Success",
  "data": {
    "id": 1,
    "name": "Example"
  }
}
```

Created-resource example:

```json
{
  "code": 201,
  "message": "Created",
  "data": {
    "id": 100,
    "title": "New item"
  }
}
```

## Error responses

A JSON error body uses the same `code/message/data` structure. The HTTP status and numeric `code` express the general error category; an RCODE, when present, expresses the specific reason. Structured error details belong in `data` and must be constrained by the endpoint or project model. Do not expose secrets, credentials, or private internal information.

```json
{
  "code": 400,
  "message": "[RCODE:VALIDATION_FAILED] request validation failed.",
  "data": {
    "field_errors": [
      { "field": "name", "message": "[RCODE:REQUIRED] name is required." }
    ]
  }
}
```

When there are no additional error details, `data` is `null`:

```json
{
  "code": 403,
  "message": "[RCODE:FORBIDDEN] access denied.",
  "data": null
}
```

English text in `message` may assist developer diagnosis but is not a stable protocol member. Do not include security-sensitive information in `message` or `data`.

## Paginated response model

This standard defines a general page-number pagination model. A project may select another pagination method in P2, but must fully define request parameters, response members, ordering stability, termination conditions, empty results, and compatibility. Do not mix pagination models without declaring the format.

`data` uses this structure:

| Member | Type | Required | Description |
| --- | --- | --- | --- |
| `page` | `int64` | Yes | Current page number; the page origin is stated by the project or endpoint. |
| `page_size` | `int64` | Yes | Target number of records per page; the valid range is stated by the project or endpoint. |
| `page_total` | `int64` | Yes | Total number of pages; zero for an empty result. |
| `count_page` | `int64` | Yes | Number of records actually returned on the current page. |
| `count_total` | `int64` | Yes | Total number of matching records. |
| `items` | `{ItemModel}[]` | Yes | Records on the current page; define the item model according to P1-06. |

## HTTP status and response body

- Body `code` equals the actual HTTP status code.
- `204 No Content` has no response body; do not include `code`, `message`, or `data`.
- A `202 Accepted` response should describe the accepted operation or how to query its progress; do not imply that processing is complete.
- Status codes with specific HTTP semantics, such as `206 Partial Content`, must follow their protocol requirements for headers and body; do not apply an ordinary JSON example blindly.
- File, SSE, and other streaming responses follow the media type declared by the endpoint and do not use this JSON envelope.
