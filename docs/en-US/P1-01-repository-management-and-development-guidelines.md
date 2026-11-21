# Repository Management and Development Guidelines

[简体中文](../zh-CN/P1-01-仓库管理与开发规范.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer  
**Applicability:** Reusable template for an open-source software repository

This document defines reusable principles for repository management, development, collaboration, and release. It is a template, not a project-specific policy. Each project must adapt it to its actual technology, license, users, risk, and maintenance capacity before treating it as an effective policy.

## 1. Repository Management

### 1.1 Repository ownership and authority

1. The official repository is the authoritative source for the project version it represents.
2. Ownership, official releases, issue tracking, and community collaboration should use a stable project-controlled account or organization where appropriate.
3. The project repository, its official channels, and its release authority should be identifiable to users and contributors.
4. Personal accounts may be used for development, but should not unintentionally become the only asset or access-control point for a project.

### 1.2 Repository principles

1. Keep the default branch buildable and testable when the project has an implementation.
2. Do not make direct changes to a protected or stable branch without the required authorization and review.
3. Never commit API keys, passwords, private keys, credentials, personal data, customer data, or other sensitive information.
4. Do not commit build output, temporary files, local IDE settings, or unrelated large files unless the project has a documented reason.
5. Preserve third-party copyright, license, patent, trademark, and attribution notices.
6. Do not publish a version as official without authorization from the project maintainers.
7. Do not use project branding in a way that falsely implies official endorsement.

### 1.3 Repository structure

Use a structure that reflects the actual technology and maintenance needs of the project. A possible structure is:

```text
repository/
├── .github/
├── deploy/
├── design/
├── docs/
├── src/
├── tests/
├── tools/
├── .editorconfig
├── .gitattributes
├── .gitignore
├── CHANGELOG.md
├── CODE_OF_CONDUCT.md
├── CONTRIBUTING.md
├── LICENSE
├── NOTICE
├── README.md
└── SECURITY.md
```

Do not create empty directories or files merely to make the repository look complete. Project-specific files and documents belong in the actual project repository; agent workspace files and temporary work products do not.

## 2. License and Copyright

### 2.1 License selection

1. Select a license that matches the project's goals and distribution model.
2. Place the complete, authoritative license text in the repository's `LICENSE` file.
3. Obtain standard license text from a trustworthy official source.
4. Do not modify standard legal terms and continue to describe the result as the unmodified standard license.
5. State the selected license and its SPDX identifier in the project documentation.

### 2.2 Copyright and attribution

1. Copyright ownership must reflect the actual rights holders.
2. Do not claim exclusive ownership of third-party code, dependencies, external contributions, images, fonts, models, or other assets.
3. Preserve applicable copyright, patent, trademark, license, and attribution notices.
4. If a source file carries a copyright or SPDX header, use the project's approved format and apply it only where accurate.
5. Contributors retain rights in their original contributions unless a separate, explicit agreement provides otherwise.

### 2.3 Modification and redistribution

Project documentation should accurately summarize the obligations of the selected license without replacing the license text. Distributors and users must follow the applicable license terms, including requirements concerning license copies, modification notices, attribution, and `NOTICE` files where applicable.

### 2.4 Branding

An open-source license does not automatically grant trademark or official-brand rights. The project should state how its name and marks may be referenced and should prevent modified or unrelated distributions from being presented as official releases.

## 3. Code and Naming

### 3.1 Language policy

Project policy should specify the languages used for:

- Identifiers and public API names;
- Protocol fields and configuration keys;
- Source comments and API documentation;
- Error and log messages;
- Commit messages;
- User-facing and maintainer-facing documentation.

Use one language policy consistently. Follow the established conventions of the selected programming language and framework unless the project has a documented reason to differ.

### 3.2 Naming rules

1. Follow the mainstream naming conventions of the selected language and framework.
2. Use clear names that express intent.
3. Avoid inventing unexplained abbreviations; retain established technical terms where they are standard in the ecosystem.
4. Keep language boundaries explicit: types, members, variables, and parameters inside a language follow that language and framework's conventions; input and output field names crossing a language boundary follow a stable wire-protocol naming rule and do not vary by server or client implementation language.
5. JSON API field names use `snake_case`. Map protocol fields to internal language names through serialization or mapping mechanisms; for example, JSON `user_id` may map to .NET `UserId`. Do not change an external field name to match an internal naming preference.
6. Do not sacrifice language or framework conventions merely for superficial uniformity. Internal language names and wire-protocol names belong to different boundaries and must not override each other.

### 3.3 Comments and documentation comments

Comments should explain decisions, constraints, boundaries, failure handling, concurrency, resource ownership, or other behavior that is not clear from the code. Avoid line-by-line narration, stale design notes, and duplicated translations. Complex design explanations belong in maintained project documentation.

This section covers **behavioral comments** (explaining why the code does something). **Declaration comments** (documenting what a type or member is and does) are governed by the language-specific profiles in §3.6. When a method, function, or code block contains complex logic (multiple branches, nested loops, non-obvious business rules, or multi-step algorithms), each logical step should have a comment explaining its purpose. Step-level comments are not subject to the "avoid line-by-line narration" guidance above. Consider using the language's block-grouping mechanism (e.g., `#region` / `#endregion` in C#) to separate steps when a method or block is long enough that visual grouping would improve readability.

### 3.4 Code quality

1. Prioritize correctness, maintainability, and testability.
2. Do not add abstractions or dependencies without a clear need.
3. Do not hide failures to create an appearance of success.
4. Handle failure paths explicitly for resource limits, concurrency, and request lifecycles.
5. Test critical behavior.
6. Add a regression test when practical when fixing a defect.
7. Do not weaken required behavior merely to make a test pass.
8. Never claim to have run checks that were not run.
9. Select formatters, analyzers, test frameworks, and directory conventions according to the actual technology stack.

### 3.5 File and module responsibilities

1. Keep each source file or module focused on one responsibility.
2. Unless the language or framework has a contrary convention, keep one type in each file and name the file after that type. This applies to classes, structs, enums, delegates, and interfaces. The only exception is a nested class defined within its containing class.
3. Keep related code in subdirectories or packages that reflect its responsibility, and keep namespaces or package names consistent with the directory structure where the language supports that convention.
4. Split independent domain areas into separate projects or packages when project size and complexity justify it; do not create layers only for formal completeness.
5. Place data-transfer and other plain-data types in an appropriate model or data package when this improves discoverability.

### 3.6 Conditional language profiles

The following rules apply only when the corresponding language is used. A project may refine them in its P2 documents when its framework or established ecosystem convention requires it.

**C#/.NET:**

- Types, properties, methods, and events use `PascalCase`; parameters and local variables use `camelCase`.
- Use established .NET forms for technical abbreviations, such as `LlmClient`, `ApiClient`, `HttpClient`, `JsonSerializer`, `XmlDocument`, and `Id`. Avoid expanding widely recognized technical abbreviations (LLM, API, HTTP, URL, JSON, XML, SQL, DTO, CPU, GPU, etc.) into full words.
- Keep external protocol fields separate from internal identifiers. JSON API fields use `snake_case` and map to idiomatic C# members through serialization configuration; internal property names must not change wire field names.
- A single file must not contain multiple types such as enums, delegates, or internal helper classes. The only allowed exception is a nested class defined within its containing class.
- Declaration comments are required for every member. This includes types, constructors, fields, properties, events, and methods. Use `///` XML doc comments for types, constructors, properties, events, methods, and parameters; use `//` single-line comments for fields. Document the purpose and, where relevant, constraints or valid values.
- Complex logic must be annotated with step-level comments explaining the approach, business rules, or the reason for special handling. Use `#region` / `#endregion` to group logical steps when a method or block is long enough that visual grouping would improve readability.

**Python:**

- Use `snake_case` for packages, modules, functions, methods, variables, and parameters; use `PascalCase` for classes, exceptions, enums, and type aliases; use `UPPER_SNAKE_CASE` for constants; prefix private members with `_`.
- Use docstrings for modules, classes, functions, methods, and exceptions. **Every module, class, function, method, and exception must have a docstring.** Describe parameters in `Args:` sections, and add type annotations to public APIs.
- Keep modules focused on one responsibility, use absolute imports, and expose intended public APIs through `__init__.py` where the package design requires it. Complex logic must be annotated with step-level comments explaining the approach, business rules, or the reason for special handling.
- Use the test naming style required by the selected Python test framework; do not assume a framework-specific style when the project has chosen another framework.

### 3.7 Database schema changes

When a project uses an ORM or another schema-management system, use its documented migration or schema-versioning mechanism where that is the project's chosen source of truth. Do not mix unmanaged manual schema changes with the managed process unless the project documents and verifies the exception.

## 4. Documentation and Languages

1. Documentation should identify its source language and any maintained translations.
2. If one language is the factual source, state that explicitly.
3. Keep translated versions technically consistent with the source version.
4. Do not mix multiple natural languages in one document unless the document has a clear reason to do so.
5. Update the source version first, then review and update maintained translations.
6. If a translation cannot be updated immediately, mark its status rather than presenting stale content as current policy.
7. Do not translate machine-readable files, license texts, third-party licenses, or standard protocols unless the project requires it.

## 5. Git Commit Messages

### 5.1 Authorization

Do not automatically commit, push, merge, or release changes without the authorization required by the project's workflow.

### 5.2 Format

A project may adopt Conventional Commits or another documented format. If Conventional Commits is selected, use:

```text
<type>(<scope>): <description>
```

Typical types include `feat`, `fix`, `refactor`, `perf`, `test`, `docs`, `build`, `ci`, and `chore`.

### 5.3 Writing requirements

- Describe the main purpose clearly and concisely.
- Use a specific verb and avoid vague titles such as `update code` or `fix bug`.
- Keep one coherent logical change in each commit where practical.
- Put reasons, constraints, compatibility notes, or impact in the body when needed.
- Never include secrets or sensitive data.
- Do not add AI signatures or model markers unless the project explicitly requires them.

### 5.4 Pre-commit checks

Before committing, review:

- Repository status and the complete diff;
- Whether every staged file belongs to the task;
- Whether sensitive data, temporary files, or unrelated changes are present;
- Test, build, format, and static-check results;
- Whether maintained documentation is synchronized;
- Whether the message accurately describes the change.

### 5.5 Commit author

Use the authorized project contributor identity. An AI agent is a collaborator, not an automatic substitute for the human or organization responsible for the commit.

## 6. Pull Requests and Contributions

A contribution guide should describe accepted contribution types, issue reporting, local setup, validation commands, pull-request expectations, review responsibilities, and merge authority.

A pull request should explain:

1. The problem being addressed.
2. The implementation approach.
3. The impact on existing behavior.
4. The checks that were run and their results.
5. Compatibility, migration, security, or documentation implications.

Contributors must have the right to submit their work and must not introduce code or assets with incompatible or unknown licensing. Review should confirm correctness, tests, security, dependency necessity, documentation, and attribution.

## 7. Release and Security

### 7.1 Release

A release should have:

- A clear and traceable version identifier;
- A record of important changes and known limitations;
- Verified build and test results appropriate to the project;
- Complete license, attribution, `NOTICE`, and third-party information;
- Release notes that do not promise more than the evidence supports.

Do not label an unverified build as stable.

### 7.2 Security issues

Do not require people to disclose unpatched vulnerabilities in public issues. Provide a private reporting channel and explain the information to include, supported versions, maintainer responsibility, triage, remediation, and disclosure expectations. Any response-time target must reflect actual maintenance capacity.

### 7.3 Dependencies

Before adding a dependency, assess its necessity, maintenance status, license compatibility, security risk, and effect on reproducibility. Maintain required third-party license and attribution information separately from the project's own license.

## 8. Relationship to Project-Specific Documents

This P1 template defines reusable principles only. A project must create its project-specific P2 documents for concrete choices, including:

- Project name, ownership, repository URLs, and contacts;
- Selected license and copyright notices;
- Actual languages, frameworks, tools, and directory layout;
- Branch, review, release, and support policies;
- Concrete commands, security channels, supported versions, and maintainer roles.

When this template is copied, remove or adapt every statement that is not true for the target project.

This document is a management guideline and does not replace the legal license text or applicable law. If a conflict exists, the license text and applicable law govern their respective legal scope.
