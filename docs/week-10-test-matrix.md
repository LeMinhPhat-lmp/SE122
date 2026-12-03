# Week 10 test matrix

Docker-backed tests run only with `AERS_RUN_INTEGRATION_TESTS=1` (decision A71). Every test id appears once.
Common assertions of every `IT_W11_20…45` test (`ChainHarness.AssertInvariantsAsync`): tasks terminal; ancestry from the parent row; two history rows; one `task.created`, two `task.status_changed`; terminal TTL on `{prefix}task:{id}`.

## W11 — recursion and dumb relay (T-07)

| Id | Topology | What is asserted |
|---|---|---|
| IT_W11_20 | caller → Company Research | 1 row, depth 0, chain `[caller]`, completed |
| IT_W11_21 | caller → Job Search → Company Research | 1–3 children at depth 1, chain `[caller, JS]`, row count equals the trace |
| IT_W11_22 | caller → Recommendation → {Job Search → Company Research, CV Analysis} | depths 0/1/2, chains `[caller, Rec]`, `[caller, Rec, JS]` |
| IT_W11_23 | M → {B ∥ C} with a barrier | the chain completes only if both run concurrently; both rows created before either completes |
| IT_W11_24 | M → {B fast ∥ C slow} | B completes before C; M after C |
| IT_W11_25 | A → A (root self-call) | rejected `CYCLE_DETECTED` at creation, no row, one `policy.rejected`, no `task.created` |
| IT_W11_26 | A → B → A | B's child rejected; only T1 row; root fails `CYCLE_DETECTED` |
| IT_W11_27 | A → B → C → A | 2 rows, chain of T2 `[A, B]`, C's call rejected |
| IT_W11_28 | A → B → C → B | B is in the chain `[A, B]`; 2 rows, one rejection by C |
| IT_W11_29 | A → B → B | self-call inside a chain rejected |
| IT_W11_30 | M → {B ∥ C}, both → D | not a cycle; D has two rows with chains `[caller, M, B]` and `[caller, M, C]`; no rejection |
| IT_W11_31 | M → B → D, then M → C → D | not a cycle; branches sequential; 5 rows |
| IT_W11_32 | linear chain, last task depth 3 (limit 3) | 4 rows, depths 0–3, all completed |
| IT_W11_33 | linear chain, would reach depth 4 | root fails `DEPTH_EXCEEDED` with `maxDepth=3, depth=4`; 4 rows, no row for depth 4; one `policy.rejected` |
| IT_W11_34 | caller → Rec → JS → CR(Loopback) → Rec | `UPSTREAM_FAILED` at root and middle, `childCode` `UPSTREAM_FAILED`, leaf `childCode=CYCLE_DETECTED`, `childTaskId` links down the rows |
| IT_W11_35 | JS with a failing stub Company Research | ordinary failure skipped; search completes without company notes |
| IT_W11_36 | stub fails with `CYCLE_DETECTED` | never skipped; `UPSTREAM_FAILED`, `childCode=CYCLE_DETECTED` |
| IT_W11_37 | X1 → X2 → X3 → JS, enrichment at depth 4 | AERS rejects `DEPTH_EXCEEDED`; JS fails `UPSTREAM_FAILED`; no Company Research row |
| IT_W11_38 | stub fails `UPSTREAM_FAILED{childCode=CYCLE_DETECTED}` | never skipped |
| IT_W11_39 | B → C → D(silent), timeout 2 s | all `TASK_TIMEOUT`; `deadline_at` monotonic; `completed_at ≥ deadline_at`; spread ≤ 1.5 s; late result `TASK_STATE_CONFLICT` |
| IT_W11_40 | B drops and reconnects within grace, then calls C | chain completes; B invoked once |
| IT_W11_41 | root caller away while the chain completes | result delivered after reconnect (≥ once), acked, `acknowledged_at` set, no second delivery |
| IT_W11_42 | M fans out 8 children, limit 5 per window | 5 child rows, 3 × `RATE_LIMITED` audit, root fails `RATE_LIMITED` |
| IT_W11_43 | two concurrent roots B → C | separate root ids and ancestry |
| IT_W11_44 | linear chain of 3 | Redis runtime state `status=completed` with terminal TTL for each task |
| IT_W11_45 | linear chain of 3 | output nests back to the root; every row has an output |
| IT_W11_50 | full JobHunt chain | only the five baseline audit types; every `task.created` names the agent that received the parent invocation; task count equals trace submissions + 1; no `policy.rejected` |
| ArchitectureTests | — | `ServerHasNoDomainKnowledge`, `ServerProjectsDoNotReferenceClients` (always run); `Scanner_FlagsAForbiddenTermAndNamesIt`, `AllowList_IsLimitedToConfigurationAndDocs` |

## W12 — instance identity (T-08)

| Id | What is asserted |
|---|---|
| IT_W12_01 | `GET /health` body has `status` and `instance` only |
| IT_W12_02 | `X-Aers-Instance` on health, discovery, 401 and 404 responses |
| IT_W12_03 | two hosts report their own ids |
| IT_W12_04 | hub `Whoami` returns the configured id; the connection mapping names the same instance |
| IT_W12_05 | `ExposeHeader=false` removes the header, `/health` still names the instance |
