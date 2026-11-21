# API Enum Template

[简体中文](../zh-CN/P1-07-API枚举模板.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer
**Document nature:** Reusable API enum definition template
**Applicability:** API model members, API parameters, and other protocol fields

This document defines the logical representation of an API enum. A member name may differ from its wire value; the wire value is stable and must not vary by implementation language. For string enum values in JSON APIs, casing and spelling must be fixed by the protocol. Serialization and language-member mappings belong in implementation notes.

## {API enum name}

### Revision history

| Version | Date | Change | Reason |
| --- | --- | --- | --- |
| {Version} | {Date} | {Change} | {Optional reason} |

### Description

{Purpose, allowed values, and compatibility}

### Usage

Enums may be used for API model member types, API parameter types, and related fields.

Use: `ENUM:{API enum name}`

### Member list

> The member name is a logical identifier used in documentation and code. The member value is the value used by the wire or persistence layer. Equal names mean the wire value matches the member name.

| Member name | Member value | Value type | Status | Description |
| --- | --- | --- | --- | --- |
| {Member name} | {Number/text/another defined value} | {Type} | {Active/Deprecated} | {Description} |

### Compatibility rules

- Do not arbitrarily modify or reuse a published enum value.
- When adding a value, clients should handle unknown values unless the protocol explicitly forbids forward compatibility.
- When removing or deprecating a value, record migration and the effective version.
- Member names, member values, and display labels are different concepts and must not be conflated.

### Implementation mapping

| Logical item | Implementation item | Notes |
| --- | --- | --- |
| {Member or enum} | {Language type, serialized value, or database representation} | {Mapping notes} |
