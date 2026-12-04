# Formula Engine, Step 1: Evaluate With Typed Parameters

Status: **done (2026-12-03). The typed engine is the only formula engine.** The `FormulaEngine:Mode` switch, shadow mode and the legacy text-pasting engine were removed the same day, on the chairman's instruction, after Phases 0 to 2. See "Phase 3 and 4" below for the final state and what changed from the decisions in section 8. The Phase 1 and Phase 2 sections are kept as the record of how the design was checked.
Related work already done: `DaysBetween`, whole-token replace, save-time warning, conditional assignment fix, logging in catches.

## 1. The problem in one paragraph

Today the engine builds an expression string by pasting each field's value into the formula text, then evaluates that string (`RightSideAssignmentEXpressWithRealValue` + `ParseAndEvaluteExpress`, [AppTransactionFormulaBL.cs](../../APP.BL/TenantBusiness/AppTransactionFormulaBL.cs)). Because every value becomes text, dates are strings, blank numbers become `0`, number and date formats depend on the server's regional settings, and a text value can alter the formula. Step 1 stops pasting values. Each field becomes a typed variable, and the formula is parsed once and reused.

## 2. Key fact that makes this feasible

Field tokens such as `transactionfieldid_123` are already valid identifiers. DynamicExpresso (2.16.0, already referenced in [APP.BL.Core.csproj](../../APP.BL/APP.BL.Core.csproj)) accepts typed `Parameter` objects. So:

- **Stored formulas do not change.** No database migration, no re-saving.
- **The editor does not change.** Users still click `[Field]` buttons.
- **Rollback is a config switch**, not a data restore.

## 3. Design

New folder `APP.BL/TenantBusiness/FormulaEngine/`, each file under 300 lines:

| File | Job |
|---|---|
| `FormulaValueTypes.cs` | Map a field's control type to a .NET type, and convert a stored value to it. |
| `TypedFormulaEvaluator.cs` | Build the parameter list, parse once, cache, invoke. |
| `FormulaEngineMode.cs` | Read the `FormulaEngine:Mode` setting (`Legacy`, `Shadow`, `Typed`). Default `Legacy`, same pattern as `AgentMemory:Mode`. |

**Type map (first proposal, to be confirmed by the spike):**

| Control type | .NET type | Blank becomes |
|---|---|---|
| Numeric | `double` | `0` (same as today) |
| Date, DateTimeDetail | `DateTime?` | `null` |
| TextBox, Memo, AutoGeneration | `string` | `""` (same as today) |
| DDL, RadioButtons, Progress, Image | `int?` | `null` (same as today) |
| CheckBox | `bool?` | `null` (today: `""`) |
| Time | `string` "HH:mm"; minutes in the datetime path | today's behavior kept per path |
| JsonObject, Label, RGBColorDisplay | not passed | unchanged |

**System tokens** (`[CurrentUserID]`, `[CurrentPartnerID]`, `[CurrentUserIPAddress]`, `[Today]`, `[Now]`) become named parameters supplied by the evaluator, instead of text replaced per call.

**Cache:** key is the expression text plus the ordered parameter names and types. Bounded size. `Lambda.Invoke` runs per row with new values.

**Legacy fallback routing.** In step 1 these keep using the old path, detected from the expression or function type:
- JSON helper functions (`GetJsonNodeValueByPath`, `FindOneItemFromJsonArray`, `GetOneItemFromJsonArrayByIndex`). They work by text regex on the expression and need their own rewrite.
- SQL scalar formulas, DateDiff, Encrypt, Decrypt.
- The workflow condition in [AppProjectWorkFlowDataFormSynchBL.cs:452](../../APP.BL/TenantBusiness/AppProjectWorkFlowDataFormSynchBL.cs#L452). It uses a different engine (`Evaluator.EvaluateToObject`) and relies on the empty-text result starting with `""`.

**Call sites to move onto the new evaluator:**
1. `ProcessOneLineAssignment`, both the regular and the datetime branch.
2. Boolean rule message and boolean delete-row result.
3. [AppCascadingBL.cs:411](../../APP.BL/TenantBusiness/AppCascadingBL.cs#L411) (conditional actions).
4. [AppMasterDetailFormDataLoadBL.cs:1550](../../APP.BL/TenantBusiness/AppMasterDetailFormDataLoadBL.cs#L1550) (conditional lock or hide; results are cached per formula text within a request).
5. Search-view formulas (they go through `DoOneFormulaCalculation`, so they are covered by 1 and 2).
6. The save-time check in `AppTransactionFormulaBL.SaveCheck.cs`. It becomes stricter and more accurate, because typed parameters let it catch real type errors and stop flagging valid date math.

## 4. Phases

**Phase 0: spike and inventory (small).** Answers questions that change the design. No production code.
- Confirm in DynamicExpresso 2.16.0: nullable `DateTime` and `double` arithmetic and comparison, `x == null`, ternary with mixed types, string plus number, `string.IsNullOrEmpty`, and concurrent `Parse` and `Invoke`.
- Characterize today's behavior with tests: integer division (`[A] / [B]` with values 5 and 2 probably gives 2 today), scientific-notation values, negative numbers (`a - -5`), blank checkbox.
- Find out how `[5 Days]` style date constants are evaluated today. The `DateTimeOperators` helper exists, but I did not see it used in evaluation.
- Pull the real formulas: a read-only SELECT over `AppTransactionUnitFormula` and the conditional-formula columns (`BooleanConditionFormula` and similar) in each tenant database. Save the result outside the repo, since it is customer data. Output: how many distinct formulas, how many use JSON helpers, SQL, date constants, `?:`.

**Phase 0 results (2026-12-02, [FormulaSpikeTests.cs](../../APP.BL.Tests/TenantBusiness/FormulaSpikeTests.cs), DynamicExpresso 2.16.0).** The design holds. Still open: how `[5 Days]` constants are evaluated today. The corpus query is done (next table).

| Question | Result |
|---|---|
| Integer division today | Confirmed: `5 / 2` gives `2`. Typed `double` gives `2.5` (decision 1). |
| Regional settings today | Confirmed bug: on `de-DE` or `fr-FR` a pasted `2.5` becomes `2,5` and the formula throws a syntax error. Typed evaluation is unaffected. |
| `DateTime?` arithmetic | Works. `end - start` gives a `TimeSpan`, `(end - start).Value.Days + 1` gives 5, and a blank (null) operand gives `null`. |
| `DateTime?` comparison | Works. `end >= start` is correct, and false when either side is blank. |
| `int?`, `bool?` | `ddl == 3` and `cb == true` work, and are false when blank. Today a blank checkbox (`"" == true`) throws. |
| `DaysBetween` with typed dates | Works, and gives 0 when blank. |
| Text with quotes | A value containing `"` compares correctly as a parameter. No injection. |
| Mixed-type ternary (`c ? 1 : "a"`) | Throws in both engines. No change. |
| Concurrency | 4,000 parallel parse-and-invoke calls on one shared interpreter: 0 errors. |
| `double / 0` | Gives infinity, no error. See the new risk below. |

**Corpus results (2026-12-02, read-only SELECT on `TenantDB_ACME3` on the dev server; `AppTenantTemplateDB` holds the same formulas; `TenantDB_CGS` has none; the other databases on that server do not have this table).** The raw rows were saved outside the repo.

| Finding | Count |
|---|---|
| Rows in `AppTransactionUnitFormula` | 19 |
| Blank rows (saved empty, skipped at runtime) | 5 |
| Lead-function JSON rows (`OperationType` 11, not an expression) | 2 |
| Expression formulas, all `OperationType` 1 (assignment) | 12 |
| Of those, on live form fields | 8 |
| Of those, tied to search views that no longer exist (stale, never run) | 4 |
| Boolean rules (warning, error, delete row) | 0 |
| Conditional assignments, conditional actions, workflow conditions | 0 |
| Formulas using JSON helpers, system tokens, date constants, `;`, SQL, DateDiff, Encrypt | 0 |
| Formulas using division | 1 (stale, already `100.0`, so real division) |

What this means for the plan:
- **Decision 1 (division) changes no live formula here.**
- **The legacy-fallback routes (JSON, SQL, DateDiff, Encrypt) are not exercised by this data.** Keep them, but they are low priority to verify.
- **Date math has no real-world coverage in this data.** The only date formula is the Leave Request test formula, so unit tests and the Playwright pass carry the date risk, not the corpus.
- **This is a small dev tenant.** It cannot show what customer tenants contain. Shadow mode (Phase 2) on real tenants is what proves safety; the corpus only gives the harness a starting set.
- **The editor saves blank formula rows** (5 of 19). They are harmless, but worth not saving.

**Phase 1: build behind the flag (medium).** The three new files, the call-site changes, and unit tests. `Mode = Legacy` by default, so behavior is unchanged.

**Phase 1 results (2026-12-03).**

Files (all under 300 lines): `APP.BL/TenantBusiness/FormulaEngine/FormulaEngineMode.cs`, `FormulaValueTypes.cs`, `TypedFormulaEvaluator.cs`, plus one routing file, `AppTransactionFormulaBL.EngineMode.cs` (not in the original plan; it holds the Legacy/Shadow/Typed switch, the system-token values and the shadow comparison). The setting is read in `AppAI.Web/Program.cs` from `FormulaEngine:Mode`; `appsettings.json` ships `Legacy`. The environment variable `FormulaEngine__Mode` overrides it.

Call sites moved onto the router (the legacy call is passed in as a delegate, so `Legacy` mode runs exactly the old code):
- assignment, regular and datetime branches (`DoOneFormulaCalculation_ProcessOneLineAssignment`)
- Boolean rule message and Boolean delete-row result
- conditional actions (`AppCascadingBL`)
- conditional lock or hide (`AppMasterDetailFormDataLoadBL`; its silent catch now logs)

Behavior: `Typed` falls back to legacy for that formula (and logs a warning) when the typed engine cannot parse or run it. JSON-helper formulas always stay legacy. SQL, DateDiff, Encrypt and JSON-object assignments never reach the router. Workflow conditions are untouched (decision 4). A non-finite result becomes `0` and is logged. Field tokens match case-insensitively, as before.

Verified:
- 26 new test cases (`TypedFormulaEngineTests.cs`): Leave Request date math, text-versus-date comparison, `en-US`/`de-DE`/`fr-FR`, quote injection, token collision and case, blank values, real division, divide by zero, routing and fallback, shadow result and error behavior, cache reuse, 2,000 parallel evaluations, mode parsing, shadow classification. Whole suite: 318 passed, 3 failed (the same 3 Documents export tests as before this work).
- Live, Leave Request form, Calculation button (no record saved): in `Shadow` mode the form showed the legacy result and logged `FormulaShadow improved` for a blank end date (legacy threw, typed gave 1). In `Typed` mode the Days field gave 1 (blank end date), 8 (12/24 to 12/31), 10 (to 01/02/2027), then 8 again.

Finished later the same day:
- **Save-time check (call site 6).** In `Typed` mode, `CheckFormulaCanEvaluate` first parses as legacy text; if that fails it parses with typed parameters (system tokens included, sample values per control type). A formula is reported only when neither engine can parse it, because `Typed` falls back to legacy at runtime. So valid typed date math such as `(End - Start).Value.Days + 1` is no longer flagged, and `End - Start + 1` into a number still is. `Legacy` and `Shadow` checks are unchanged. The result is still a warning after the formula saves, not a block.
- **Decision 3.** In `Typed` mode, a Boolean Error rule that neither engine can evaluate now returns a "rule could not be evaluated, so the data was not saved" message that names the rule, which blocks the record save. In `Legacy` and `Shadow` it still passes and logs. Warning rules never block. Interpreted as the record save at runtime; blocking the formula-definition save was not done.
- 10 more test cases (`TypedFormulaRuleAndCheckTests.cs`). Suite: 328 passed, 3 failed (the same Documents export tests).
- Not live-checked: a real Error rule in a browser (the dev tenant has none; I did not add one to your data).

Findings:
- **`[5 Days]` constants are not evaluated by the expression path.** `DateTimeOperators` is parsed in the DTO but never used by the BL, so today a formula containing `[5 Days]` leaves the token in the text and fails to parse. Typed fails the same way and falls back to legacy, so nothing regresses. If customers use them, they need a feature, not a migration.
- The date-path test `IsContainDateConst` is a substring match, so any formula containing the word `Days`, `Now`, `Null` and so on takes the datetime path, including `DaysBetween(...)`. Typed merges both paths, so this no longer matters there.
- Typed division is real only when a field is involved. A literal `5/2` is still integer division (DynamicExpresso). Decision 1 holds for field values.
- Not yet covered by a live check: Boolean Error rules (none exist in the dev tenant), conditional actions, conditional lock or hide, `[Today]`/`[Now]`/`[CurrentUserID]` in a live request. They are covered by unit-level routing tests only, except system tokens, which have no unit test because they need `ServerContext`.

**Phase 2: shadow mode (medium, mostly waiting).** With `Mode = Shadow`, each evaluation runs both engines, returns the legacy result, and logs any difference (formula text, both results). Differences are sorted into:
- same
- legacy threw or was wrong and typed is right (an improvement)
- different and needs a human decision

Run it on dev and test tenants with real forms. Exit criterion: no unexplained differences.

**Phase 2 progress (2026-12-03).**

Built:
- `FormulaShadowStats` (counts every comparison, logs each differing formula once per kind, writes `FormulaShadow summary: total=.. same=.. improved=.. typed-failed=.. both-failed=.. different=..` every 100 comparisons).
- Differential harness, `FormulaDifferentialTests.cs`: 32 formula shapes (arithmetic, division, ternary, dates, text, rules) times generated inputs per control type (up to 400 rows per formula), each run through both engines and sorted into same / improved / typed-failed / both-failed / different. It fails on any "different" row that is not on the known list. A second test reads a real formula export from `FORMULA_CORPUS_FILE` (`formula|fieldId:controlType;...`, kept outside the repo).

Results:
- **Real dev-tenant formulas (8 live):** all `same`, except blank-date cases of the Leave Request formula, where legacy throws and typed answers (`improved`).
- **Synthetic corpus:** `same` for arithmetic, text and checkbox rules. `improved` where legacy throws: blank checkbox compared to `true`, a blank number in a ternary, `DaysBetween` with a blank date (the pasted blank leaves an empty argument), and `string.IsNullOrEmpty(...)` in an assignment (the word `Null` sends the formula down the date path, which does not quote text).
- **Live shadow run (Leave Request, Calculation button):** engines agreed on every filled-in case. The three blank-date cases logged one `FormulaShadow improved` line (deduplicated). The legacy result was returned each time.

Differences that needed a decision or a change:
1. **Division (decision 1):** `5/2` was `2`, typed gives `2.5`; `1/1000` was `0`. Expected. Legacy `x / 0` throws; typed gives `0`.
2. **`IsNumericHasValue` (changed):** the helper is `value as double?`. Legacy pasted `5` is an int, so legacy says "no value" for whole numbers and for blank (0), and "value" only for decimals. Typed numbers are all doubles, so it would always say "value". Formulas that use it now stay on the legacy engine in all modes (`LegacyOnlyMarkers`).
3. **OPEN DECISION, blank dates in a comparison:** `End >= Start`. Legacy compares text, and a blank date sorts lowest, so with Start blank, or both blank, the rule is true (passes). Typed treats a blank date as null, so the rule is false and an Error rule would block the save. Options: (A) keep typed null: strict, a rule fires when either date is blank; (B) match legacy: a blank date compares as earliest (`DateTime.MinValue`), with `DaysBetween` treating it as blank and an assigned `MinValue` written back as blank. B means no existing rule starts firing on optional dates, and costs `DateTime` non-nullable (so `.Value.Days` becomes `.Days`).

Not done in Phase 2 yet: shadow on a second, real-world tenant; the live paths still unchecked (Boolean rules, conditional actions, lock/hide, system tokens) have no data in the dev tenant to exercise them.

**Phase 3 and 4: final state (2026-12-03).** The typed engine replaced the legacy engine in one step, with no per-environment switch and no fallback. Shadow mode on real tenants was not run; the only evidence is the dev tenant, the differential harness, and unit tests. The risk that carries is: a customer formula that legacy ran but typed cannot now logs an error and leaves its field unchanged (assignments), blocks the save (Error rules), or passes (Warning rules).

Decisions changed from section 8:
- **Blank dates (the open decision): option B.** A blank date is `DateTime.MinValue`, so a comparison behaves as it always did (blank sorts before every real date; `End >= Start` passes with a blank date). `DaysBetween` and `IsDateHasValue` treat `MinValue` as blank. A formula that copies a blank date writes a blank, not year 0001. Date arithmetic is `(End - Start).Days`, not `.Value.Days`.
- **Decision 3 is now unconditional:** an Error rule that cannot be evaluated blocks the record save, in every environment.
- **Decision 4 reversed:** workflow conditions now use the typed engine. They keep their old guard: a condition that starts with a blank text or date field is not evaluated.
- **`IsNumericHasValue` means non-zero.** A typed blank number is 0, so "has a value" cannot be told from 0. The old helper only returned true for decimals.

Removed: `FormulaEngineMode`, shadow stats, the `FormulaEngine` section in `appsettings.json` and its `Program.cs` line, `ParseAndEvaluteExpress`, both text-building methods (regular and date), the three JSON text-rewriting methods, and the second engine's use in workflow conditions. The legacy-only test files (spike, differential harness) were deleted; their findings are in this document.

Kept, and why:
- **JSON helpers** (`GetJsonNodeValueByPath`, `FindOneItemFromJsonArray`, `GetOneItemFromJsonArrayByIndex`) are now ordinary functions on typed arguments (`FormulaFunctions.cs`). A JSON field is a string argument.
- **JSON-object targets** (an assignment whose target is a JSON field) still fill a template by replacing field tokens with values (`AppTransactionFormulaBL.JsonTemplate.cs`). That is templating, not expression evaluation. A helper function call inside such a template is no longer expanded.
- **DateDiff, Encrypt, Decrypt, SQL assignments, rounding/case functions:** dedicated paths that never pasted values into an expression; unchanged.
- The standalone `AppEvaluator` project and its own tests are untouched.

Verified: 323 tests passed, 3 failed (the same 3 Documents export tests as before this work). Live on the Leave Request form, Calculation button: Days gave 8, 10 (across the year boundary), 1 (blank end), 1 (blank start), 1 (both blank), 8, with nothing in the error log. Not live-checked: Boolean rules, conditional actions, conditional lock/hide, `[Today]`/`[Now]`/`[CurrentUserID]`, JSON helpers and JSON-object templates (no such formulas in the dev tenant; unit tests cover the helpers, templates and workflow guard, not system tokens).

**Phase 3 (original text, superseded): switch (small).** `Mode = Typed` per environment. During the first release, if the typed engine fails to parse a formula, fall back to legacy for that formula and log it. Remove the fallback in the release after.

**Phase 4: clean up (medium).** Delete the text-substitution methods, the date-const heuristics, DateDiff, and the old catch-and-continue paths. Split the 3,000-line class by job.

## 5. Test plan

1. **Unit tests** (xUnit, same project as `FormulaEngineTests`): type mapping and blank handling per control type; culture (run under `de-DE` and `fr-FR`, where decimals use commas); a text value containing quotes and backslashes cannot change the formula; field 1 and field 12 together; cache hit and invalidation; parallel evaluation.
2. **Differential harness:** for every formula in the Phase 0 corpus, generate inputs (blank, typical, edge) per field type, run both engines, and produce the same/improved/different report.
3. **Playwright on the Leave Request form** (application 11578): Days equals 5 for 12/01 to 12/05; the end-date rule blocks an earlier end date; conditional assignment fires when its checkbox is set; text with a quote saves and calculates.
4. **Shadow log review** from Phase 2.

## 6. Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| Division changes (`5/2` becomes 2.5) | Existing totals could shift | Differential harness flags every formula with `/`. Decision 1 below. |
| Blank handling | Rules that relied on `""` or `0` may change | Keep today's blank values in v1 (table above) |
| Typed `/ 0` gives infinity (found in Phase 0) | An infinite value written to a numeric field may break saving or JSON output | The evaluator turns a non-finite result into `0` and logs it, matching today's "calculation failed, field unchanged" outcome closely enough; confirm in the differential harness |
| Conditional formulas that now run | Fixed earlier, so some formulas that were dead now execute | Already shipped; call out in release notes |
| Formula that parses today but fails typed | A user-visible regression | Legacy fallback in Phase 3; shadow mode in Phase 2 |
| Cache growth or thread safety | Production stability | Bounded cache; parallel test in Phase 0 |
| Customer formula data | Privacy | Corpus stays out of the repo; shadow log records formula text and results, not other field values |

## 7. Acceptance criteria

- With `Mode = Typed`, the Leave Request Days and end-date rule work with the formulas from [Lesson 4](../Tutor/Lesson-04-Formulas-and-Rules.md).
- Differential report has no "different, needs decision" rows left.
- No formula stored in any database was modified.
- `Mode = Legacy` restores today's behavior with no other change.
- All new files under 300 lines; no silent catch blocks; unit tests pass under `en-US`, `de-DE` and `fr-FR`.
- No new NuGet packages.

## 8. Decisions (settled)

1. **Division: real division.** `5/2` gives 2.5 in the typed engine. The differential harness flags every formula containing `/` so each change is reviewed.
2. **Blank number: stays `0` in step 1.** Moving to `null` is a later, opt-in change.
3. **A Boolean Error rule that cannot evaluate: block the save** with a clear "rule could not be evaluated" message. This applies only once `Mode = Typed`; in `Legacy` and `Shadow` it still passes and logs.
4. **Workflow conditions (second engine): stay on legacy** in step 1.
