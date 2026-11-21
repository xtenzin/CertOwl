# Open-Source Repository Governance and Release Checklist

[简体中文](../zh-CN/P1-02-开源仓库治理规范与发布清单.md)

> English is the source of truth. The Chinese document is its maintained translation.

**Document level:** P1 — Definition and template layer  
**Applicability:** Reusable template for an open-source software repository

This document defines reusable governance requirements and a release checklist. It is a template, not a project-specific policy. Apply each item according to the project's maturity, risk, users, technology, and maintenance capacity.

## 1. Goals and Principles

A well-governed repository should help unfamiliar users and contributors understand the project, use it, report problems, participate appropriately, and judge whether it is maintained.

Governance should be:

1. **Understandable:** Users can identify the project's purpose, scope, and starting point.
2. **Usable:** Necessary installation, configuration, operation, and troubleshooting information is available.
3. **Collaborative:** Contributors know how to report issues, propose changes, and participate in review.
4. **Accountable:** License, maintenance boundaries, security reporting, and project commitments are clear.
5. **Verifiable:** Build, test, release, and quality claims have evidence.
6. **Sustainable:** The project does not depend on undocumented maintainer memory.
7. **Proportionate:** Files, processes, and automation address real needs instead of creating work for its own sake.

## 2. Requirement Levels

Use three levels to distinguish required, recommended, and conditional practices.

| Level | Meaning | Application |
|---|---|---|
| M — Must | Required before public release | A missing item means release readiness is incomplete unless the project explicitly documents an applicable exception. |
| R — Recommended | Generally useful | Do not adopt only when there is a reasonable project-specific explanation. |
| C — Conditional | Applies under stated conditions | Decide according to project type, risk, scale, and audience. |

Judge whether a requirement is met by the problem it solves, not by whether a file with a particular name exists.

## 3. Repository Files and Mechanisms

### 3.1 Core project information

| File or mechanism | Level | Main purpose |
|---|---|---|
| `README.md` | M | Project purpose, scope, capabilities, limitations, setup, use, support, and documentation entry point |
| `LICENSE` | M | Formal statement of software rights and distribution conditions |
| `CONTRIBUTING.md` | M | Issue reporting, contribution, testing, and pull-request process |
| `SECURITY.md` | M | Private vulnerability reporting, supported versions, and handling process |
| `CHANGELOG.md` | R | Important changes, fixes, compatibility impact, and migration notes |
| `CODE_OF_CONDUCT.md` | R | Expected community behavior, reporting, and enforcement |
| A maintained translation of `README.md` | R | Access for important user language communities |
| `SUPPORT.md` | R | Support channels, boundaries, and exclusions |
| `CITATION.cff` | C | Academic or formal software citation |

The repository should contain only files that serve an actual need. A project may combine, rename, or omit documents when the resulting information remains clear and accessible.

### 3.2 Community collaboration

| File or mechanism | Level | Main purpose |
|---|---|---|
| `.github/ISSUE_TEMPLATE/` | R | Guide users to provide complete, reproducible issue reports |
| `.github/PULL_REQUEST_TEMPLATE.md` | R | Standardize change impact, review context, and test results |
| `.github/SECURITY.md` | C | Use when the security policy is maintained in GitHub's `.github` path |
| `.github/CODEOWNERS` | C | Identify review responsibility for important paths |
| Discussion forum | C | Support ongoing discussion or community questions when needed |
| Protected default branch and status checks | R | Reduce unchecked changes entering a stable branch |

When a hosting platform has a recognized path for a community file, follow its current documentation and avoid maintaining conflicting duplicates.

### 3.3 Engineering configuration

| File or mechanism | Level | Main purpose |
|---|---|---|
| `.gitignore` | M | Exclude build output, temporary files, and local-only files |
| `.editorconfig` | R | Establish basic cross-editor formatting behavior |
| Formatter and static-analysis configuration | M | Make code-quality checks repeatable |
| Automated tests | M | Verify core behavior and reduce regression risk |
| CI workflow | R | Automate build, test, and quality checks |
| Dependency lock or version files | C | Support reproducible builds when appropriate |
| `.gitattributes` | C | Control line endings, text classification, archives, or special files |
| Dependency update configuration | C | Automate dependency review when project scale justifies it |

M means that the capability must exist; it does not prescribe one tool or implementation.

## 4. Content Requirements

### 4.1 README

A README should answer, directly or through clear links:

- What is the project?
- What problem does it solve and for whom?
- What are its current capabilities and limitations?
- What environment is required?
- How is it installed, configured, and run?
- Where is the detailed documentation?
- How are issues reported and contributions made?
- What license applies?
- What is the current maturity and support status?

Complex installation, architecture, and operations material may live in `docs/`, but the README should provide a reliable entry point.

### 4.2 CONTRIBUTING

A contribution guide should explain:

- Accepted contribution types;
- Bug, feature, and documentation reports;
- Reproduction and environment information;
- Local development setup;
- Formatting, build, and test commands;
- Pull-request content and review expectations;
- Whether an issue should be linked;
- Who reviews changes and who decides whether to merge.

Do not publish commands that cannot actually be run or response-time promises that maintainers cannot sustain.

### 4.3 SECURITY

A security policy should explain:

- How to report vulnerabilities privately;
- Which versions are supported;
- What information a report should contain;
- Who receives and handles the report;
- The expected confirmation, remediation, and disclosure process.

Do not direct reporters to disclose unpatched vulnerabilities in public issues.

### 4.4 CODE OF CONDUCT

A code of conduct should cover expected behavior, unacceptable behavior, scope, private reporting, investigation and enforcement, and conflict-of-interest handling. If an established external code is adopted, preserve required attribution and confirm that maintainers are willing to enforce it.

### 4.5 CHANGELOG

A changelog should help users judge upgrade impact rather than merely duplicate commit history. Consider recording new features, fixes, breaking changes, configuration and API changes, security fixes, known issues, and migration instructions. Small projects may use a simple format.

## 5. License and Intellectual Property

Before public release:

1. Select a license that fits the project and verify compatibility with dependencies and included assets.
2. Place the standard license text in the repository root.
3. State the license in the README and link to the license text.
4. Record sources and license information for third-party code, images, fonts, models, and other assets.
5. Do not treat public visibility as permission to reuse content.
6. Follow the published contribution and copyright policy for submitted work.
7. Do not copy another project's license, brand assets, or documentation without permission.

Common licenses should be obtained from trusted official sources and should not be rewritten as if they were standard text.

## 6. Quality and Automation

### 6.1 Minimum quality capabilities

A public repository should have:

- A repeatable build or validation procedure;
- Automated tests for core behavior;
- Executable formatting or static checks;
- A clear rule against committing credentials and private keys;
- Records of important errors, limitations, and known risks.

### 6.2 CI

A typical initial workflow may:

1. Check out the source and install dependencies.
2. Run formatting and static checks.
3. Build the project.
4. Run automated tests.
5. Check relevant license, dependency, or security risks.
6. Preserve results that maintainers can inspect.

Start with the default branch and pull requests when appropriate. Add operating-system matrices, runtime matrices, coverage thresholds, and complex release workflows only when the project needs them.

### 6.3 Quality claims

README files, release notes, and promotional material must support quality claims with evidence. Claims about platform support, API compatibility, performance, or security should state the verification boundary, test environment, baseline, and method where relevant. Do not describe a project as absolutely secure.

## 7. Security and Repository Settings

Before public release, review:

- Accidental secrets, credentials, personal data, and internal configuration;
- Applicable secret scanning and push protection;
- Dependency vulnerability alerts;
- Applicable code scanning;
- Unnecessary write access;
- Default-branch protection;
- Private work files, test data, and internal discussions;
- Untrusted or unknown-origin binaries;
- A usable vulnerability reporting channel.

Available hosting features depend on the plan, repository type, and current configuration. Small projects need not enable every advanced feature at once, but must address credential leakage, access control, and vulnerability reporting first.

## 8. Documentation and Multiple Languages

1. Documentation exists to serve real users, not to increase file counts.
2. Important documents should be accurate, executable, and verifiable.
3. Maintained language versions must agree on important facts, including capabilities, limitations, license, and security policy.
4. Different languages may use different wording, but must not contain substantive contradictions.
5. Review maintained translations after every important policy change.
6. Mark incomplete translations clearly.
7. Automation can detect missing files or partial mismatches, but cannot replace human review.
8. Software with extensive UI text should use stable message keys and independent language resources where that lowers translation cost.

## 9. Release Checklist

Use the applicable items for an initial public release, a major version, or a significant change in project scope.

### A. Project information

- [ ] README explains purpose, scope, use, and limitations.
- [ ] Installation and operation instructions have been tested.
- [ ] Documentation links work.
- [ ] Maturity and support status are accurate.
- [ ] Repository description, topics, and social preview are appropriate where applicable.

### B. Legal and community

- [ ] The correct `LICENSE` exists at the repository root.
- [ ] Third-party asset licenses have been reviewed.
- [ ] `CONTRIBUTING.md` matches the actual process.
- [ ] `SECURITY.md` provides a usable private reporting channel.
- [ ] `CODE_OF_CONDUCT.md` is configured where appropriate and maintainers are willing to enforce it.
- [ ] Public contact channels work.
- [ ] Maintained language versions have no substantive policy conflict.

### C. Engineering quality

- [ ] The project can be built or validated as documented.
- [ ] Core tests pass.
- [ ] Formatting and static checks pass.
- [ ] Important configuration, environment variables, and startup parameters are documented.
- [ ] No obvious temporary files, unused files, or build artifacts are committed.
- [ ] CI is configured, or the reason for deferring it is recorded.

### D. Security

- [ ] No secrets or sensitive information were accidentally committed.
- [ ] Dependency risk has been reviewed.
- [ ] Repository access and default-branch settings are appropriate.
- [ ] Vulnerability reporting works.
- [ ] Public configuration contains no internal addresses, accounts, or sensitive deployment details.

### E. Version release

- [ ] The version follows the project's chosen versioning policy.
- [ ] The changelog and release notes are updated.
- [ ] Breaking changes and migration requirements are explained.
- [ ] Release packages or build artifacts have been verified when provided.
- [ ] Release notes do not exceed the evidence from validation.

Before a first public release, complete all applicable M-level items. If an R-level item is deferred, record the reason. Decide C-level items according to actual conditions.

## 10. Ongoing Maintenance

Open-source governance is an ongoing maintenance commitment.

| Timing | Maintenance activity |
|---|---|
| Every pull request | Review scope, tests, security, documentation impact, and third-party changes |
| Every release | Update changelog, release notes, compatibility, and migration information |
| Periodically | Review dependency risks, broken links, supported versions, and open issues |
| During a security event | Handle privately according to the security policy, then disclose appropriately after remediation |
| When maintenance pauses | State project status and user risks |
| When maintenance resumes or changes hands | Update maintainers, support boundaries, and related documentation |

Avoid commitments about response times, compatibility, or free support that cannot be maintained.

## 11. Project Maturity and Governance Strength

Governance strength should match project maturity and risk:

- **Experimental:** State purpose, operation, known limitations, license, instability, and maintenance uncertainty.
- **Usable:** Provide a useful README, contribution and security policies, core tests, and basic automation.
- **Stable:** Define versioning, support, compatibility, release, and continuing quality validation.
- **Critical or high-risk:** Add stronger access control, security review, incident handling, and reproducible testing.

Maturity must reflect actual evidence, not the number of files in the repository.

## 12. Applying This Template

When starting a project:

1. Copy the applicable P1 templates.
2. Create project-specific P2 documents and files.
3. Replace generic guidance with decisions that are true and verifiable for the project.
4. Remove items that do not apply and record meaningful exceptions.
5. Validate the resulting documents against the actual repository and maintenance process.
6. Revise the template only when project experience shows that a reusable rule is valuable.

Do not copy project-specific facts, promises, contacts, commands, or technology choices into another project without review.

The goal is credible, maintainable governance, not maximum document count.
