# API Definition Template

[简体中文](../zh-CN/P1-05-API定义模板.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer
**Document nature:** Reusable API definition template
**Applicability:** HTTP APIs or interfaces with compatible HTTP semantics

This document defines the structure of API documentation without binding a framework, gateway, programming language, or deployment platform. Parameter and model types should follow this P1 document set. JSON API field names use stable `snake_case` wire names and must not vary by implementation language. JSON responses follow [P1-08-api-common-responses.md](P1-08-api-common-responses.md) unless project-level documentation records an applicable exception. The wire format for instants must express UTC semantics. When OpenAPI or another machine-readable specification is used, the semantics should remain consistent and the project must identify its source of truth.

## {API name}

### Revision history

| Version | Date | Change | Reason |
| --- | --- | --- | --- |
| {Version} | {Date} | {Change} | {Optional reason} |

### Description

{Purpose, resource boundary, idempotency, and compatibility}

### Settings

- Path: {API path or path template}
- Method: {GET/POST/PUT/PATCH/DELETE/HEAD/OPTIONS}
- Authentication: {Optional: none/token/session/other}
- Identity: {Optional: none/user/admin/service/other}
- Cross-origin policy: {Optional project policy}
- Request media type: {Optional, default application/json}
- Response media type: {application/json or another defined media type}
- Versioning: {Optional}
- Deprecation: {Optional}
- Rate-limit or idempotency requirements: {Optional}

### Parameter list

| Parameter name | Parameter type | Location | Required | Default | Constraints | Description |
| --- | --- | --- | --- | --- | --- | --- |
| {Parameter name} | {Logical type, `REF:` model, `ENUM:` enum, or array type with `[]`} | {Path/Query/Header/Body/Cookie} | {Yes/No} | {Optional default; `-` means none} | {Optional length, range, format, or business constraint} | {Description} |

Path parameters must be declared in the path. Request bodies normally use a `REF:` model. Add media-type, encoding, or binary details to settings when needed.

### Response list

| Status code | Response model | Response media type | Description |
| --- | --- | --- | --- |
| {HTTP status code} | {Primitive type or `REF:` response model} | {Optional media type} | {Description} |

Use HTTP semantics for status codes. A response that is not separately declared and is covered by the common policy may refer to [P1-08-api-common-responses.md](P1-08-api-common-responses.md).

### Parameter examples

> Separate multiple parameter examples with `---`, leaving a blank line before and after the separator.

**{Parameter example name}**

> {Example description}

```{Optional parameter example language}
{Parameter example value}
```

### Response examples

> Separate multiple response examples with `---`, leaving a blank line before and after the separator.

**{Response example name}**

- Status code: {HTTP status code}
- Example description: {Description}

```{Example language, such as json, xml, or text}
{Response example}
```

### Compatibility notes

- Breaking changes: {None or description}
- Handling of newly added parameters: {Description}
- Handling of newly added response fields: {Description}
- Deprecation and migration: {Optional description}
