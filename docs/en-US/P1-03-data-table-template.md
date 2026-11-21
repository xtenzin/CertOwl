# Data Table Definition Template

[简体中文](../zh-CN/P1-03-数据表模板.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer
**Document nature:** Reusable data-table definition template
**Applicability:** Projects that describe persistent data with this logical data model

This document defines the structure of a data-table design document. It does not prescribe a database product, SQL dialect, ORM, or deployment model. Field types should refer to [P1-04-data-field-types.md](P1-04-data-field-types.md); instants use UTC semantics as defined there. Concrete database column types, storage forms, and exceptions must be documented as project-level mappings.

## {Table name}

### Revision history

| Version | Date | Change | Reason |
| --- | --- | --- | --- |
| {Version} | {Date} | {Change} | {Optional reason} |

### Description

{Purpose, data boundary, and lifecycle}

### Configuration

- Logical namespace: {Optional namespace}
- Partitioning strategy: {Optional logical strategy}
- Retention policy: {Optional retention or archival policy}
- Implementation notes: {Optional database, ORM, or migration notes}

### Field list

| Field name | Logical field type | Length/precision | Nullable | Primary key | Auto-generated | Unique | Default | Description |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| {Field name} | {P1 logical type} | {Optional length/precision} | {Yes/No} | {Yes/No} | {Yes/No} | {Yes/No} | {Optional logical default} | {Description} |

Names, defaults, and constraints describe the logical model. Database keywords, physical types, length limits, and ORM settings belong in implementation mapping.

### Index list

> Indexes describe logical query needs. Implementations do not have to use the same names or physical index types. Record alternatives when a database lacks a capability.

**{Logical index name}**

- Purpose: {Supported query or ordering}
- Unique: {Yes/No}
- Condition: {Optional logical filter}
- Implementation notes: {Optional physical index type or limitation}

| Field name | Sort order |
| --- | --- |
| {Field name} | {ASC/DESC} |

---

### Foreign-key list

> Foreign keys describe references between entities. Cascade behavior must explain its business meaning; physical constraint names and migration methods belong to the implementation layer.

**{Logical foreign-key name}**

- Local field: {Local field}
- Referenced table: {Referenced table}
- Referenced field: {Referenced field}
- Update action: {Restrict/Cascade/Set null/Other}
- Delete action: {Restrict/Cascade/Set null/Other}
- Notes: {Optional explanation}

---

### Metadata

> Metadata records versioned seed or reference data. Do not place secrets, personal data, or environment-specific data here.

| {First field} | [{Second field}] | ... |
| --- | --- | --- |
| {First value} | [{Second value}] | ... |

### Implementation mapping

| Logical item | Implementation item | Notes |
| --- | --- | --- |
| {Logical field or constraint} | {Database/ORM/migration implementation} | {Mapping, limitation, or exception} |

Implementation mapping is not fixed by this P1 template. Record it when a logical type cannot map directly, precision differs, or a database-specific capability is required.
