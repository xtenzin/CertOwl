<!--
Summary of the change and the reason. Link issues where relevant.
Describe API shape changes precisely: they need entries in both CHANGELOG files
and, for RCODEs, an update of the registry in the P2-05 document.
-->

## Scope

<!-- Which parts does this touch? src / tests / docs / deploy / .github -->

## Impact

- [ ] No public API change
- [ ] API change — noted in `CHANGELOG.md` and `CHANGELOG_zh-CN.md`
- [ ] Breaking API change — marked **Breaking** in both changelogs
- [ ] RCODE added or changed — registry updated in the P2-05 document, constants in
      `src/CertOwl/Services/Rcodes.cs`, UI wording in `wwwroot/js/api.js`

## Verification

- [ ] `dotnet build` — no errors
- [ ] `dotnet format --verify-no-changes` — no `: error` lines
- [ ] `dotnet test` — all pass (count: ____ / ____)

<!-- Anything the reviewer should know about how this was verified, and what was
NOT verified. -->
