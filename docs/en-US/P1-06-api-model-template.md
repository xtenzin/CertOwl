# API Model Template

[简体中文](../zh-CN/P1-06-API模型模板.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer
**Document nature:** Reusable API model definition template
**Applicability:** Request models, response models, error-data models, and reusable data models

This document defines the structure of an API model. Fields use logical types, and member names are, by default, the names used on the wire. JSON API field names use `snake_case`; all implementation languages must preserve the same wire names. Language member names belong in implementation mapping. Database column names are a separate storage mapping and must not be conflated with API field names.

## {API model name}

### Revision history

| Version | Date | Change | Reason |
| --- | --- | --- | --- |
| {Version} | {Date} | {Change} | {Optional reason} |

### Description

- Model purpose: {Purpose}
- Model direction: {Request/Response/Error data/Event/Shared}
- Applicable operations: {Create/Read/Update/Delete/Other}
- Compatibility notes: {Notes}

### Member list

| Wire member name | Member type | Required in request | Nullable in request | May be omitted in response | Nullable in response | Default | Mutability/visibility | Constraints and description |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| {Stable wire field name} | {Logical type, `REF:` model, `ENUM:` enum, or array type} | {Yes/No/N/A} | {Yes/No/N/A} | {Yes/No/N/A} | {Yes/No/N/A} | {Value or `-`} | {Writable/Read-only/Server-generated/Permission- or state-dependent} | {Length, range, conditions, and description} |

Member names are protocol field names. For example, the wire field `user_id` may map to `UserId` in .NET and to an idiomatic member name in another language. Such implementation differences must not change the name in JSON or another wire format.

Request and response omission semantics must be stated separately:

- An omitted request field means it was not provided. If `null` has meaning, state whether it means explicitly clear the value.
- An omitted response field is not equivalent to `null`. State whether a field may be omitted because of permissions, resource state, or protocol version.
- Empty strings, empty arrays, zero values, and defaults must not be treated as interchangeable unless defined.
- `Read-only` means clients must not write the member in requests; `Server-generated` means the server assigns it; `Permission- or state-dependent` means the response may omit it under the stated condition.

### Conditional and composite constraints

Use `REF:` to reference a model, `ENUM:` to reference an enum, and append `[]` to an element type for arrays. For parameterized reusable models, use `REF:ModelName<ParameterType>`; angle brackets are part of the model reference, not JSON member names. For example: `REF:ApiResponse<REF:CustomEntityDto>`. If a machine-readable format does not support this notation, expand it into concrete models in the mapping. Define nested structures, unions, and conditional fields in this section; examples alone are not sufficient.

| Condition | Required/allowed members | Prohibited members | Notes |
| --- | --- | --- | --- |
| {Discriminator or condition} | {Members} | {Members} | {Constraint} |

For a model with multiple variants, identify the discriminator and the model or member constraints for each variant. Also list visibility conditions based on permissions, state, or version.

### Model examples

> Separate multiple examples with `---`, leaving a blank line before and after the separator. JSON is the default representation. Examples do not replace type, requiredness, nullability, or conditional constraints.

**{Example name}**

> {Example description}

```json
{Example content}
```

### Implementation mapping

| Wire member name | Language member name | Language type/serialization mapping | Notes |
| --- | --- | --- | --- |
| `user_id` | `{Language-idiomatic member name}` | `{Type and serialization configuration}` | {Mapping notes} |

Implementation mapping records programming-language member names, types, and serialization behavior. Database columns and ORM mappings must be defined separately in data-model documentation.

### Dynamic type constraints

Use `any` only when a value is genuinely open or determined at runtime. State the allowed JSON value kinds, structural constraints, size, and other boundaries. Define a separate model for stable object structures and an explicit union for a finite set of variants; do not replace a contract with unconstrained `any`.
