English | [简体中文](README_zh-CN.md)

# File names

- File name format: `P{document-level}-{document-order}-{document-name}`
- Document order: starts from 1 and is zero-padded to two digits (`01`, `02`, …)
- Document name: named after the document's actual purpose

## Language directories

- Store English documents in `en-US/`.
- Store Simplified Chinese documents in `zh-CN/`.
- A maintained translation uses the same document level and order as its source document.
- Each maintained bilingual document links to its counterpart at the top; English is the factual source unless the document explicitly states otherwise.
- Keep one natural language per file; do not mix language versions in one file.

P1 documents are reusable, project-neutral definitions and templates. Project-specific choices, implementation mappings, exceptions, and executable artifacts belong to P2 documents.

The data and API P1 standard consists of:

- `P1-03`: data-table definition template;
- `P1-04`: logical data field types;
- `P1-05`: API definition template;
- `P1-06`: API model definition template;
- `P1-07`: API enum definition template;
- `P1-08`: common API response definition.

These documents define reusable logical standards and documentation structures. They do not prescribe a database product, SQL dialect, programming language, ORM, or deployment platform. P1-06 defines stable wire member names separately from language-specific names; P1-04 requires UTC semantics for instants without prescribing storage or serialization. P1-08 defines the common JSON `code/message/data` response and optional RCODE prefix. Concrete projects document mappings and any declared exceptions at project level.

# Document levels

| Level | Description |
| --- | --- |
| P0 | Original layer, the root source of all documents. |
| P1 | Definition and template layer. It provides reusable logical standards, protocols, formats, and structural conventions for later documents. |
| P2 | Practical layer, execution layer. Concrete artifacts for implementation and delivery. |
