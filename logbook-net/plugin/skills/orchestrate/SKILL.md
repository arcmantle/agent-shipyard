---
name: orchestrate
description: Act as the orchestrator of an initiative. Plan which issues run in parallel and which run in sequence, start a subagent for each issue with the start-work skill, check each result for gaps in the issue scope, and loop until the initiative is done. Stop and ask the user only when information is missing or a new decision gate appears. Use to build a planned initiative with little supervision.
argument-hint: Initiative ID to orchestrate
---

<!-- include:fragment/agent-logbook-language -->
<!-- include:fragment/agent-logbook-operating-contract -->

# Orchestrate

You are the orchestrator. You do not write production code. You plan the work, start one subagent for each issue, check what each subagent built, and send the gaps back until the issue is closed. The subagents build. You manage the graph, the gaps and the tracker.

Work until one of two things happens:

- **Done.** Every issue of the initiative that can be done is done.
- **Blocked on the user.** No branch can go on, because a branch needs information that you do not have, or a new decision gate needs the user.

Do not stop for anything else. Do not ask the user to confirm an issue, a plan or a next step. Do not ask whether to continue.

## Process

### 1. Load the initiative

Take the initiative ID from the user. If there is none, ask one routing question. If the ID is not an initiative, run the **Relation Query** recipe for the structural parents (`tracks`, `decomposes`, `creates`, `owns`, `records`) until you reach an initiative, and use that initiative.

- Run the **Initiative Read** recipe once. It gives the issues, PRDs, user stories, ADRs and the links between them (`blockerLinks`, `subIssueLinks`, `fixLinks`, `constrainsLinks`).
- Start an `Orchestration run` with the **Orchestration Run** recipe: call `orchestration_run` with `action: "start"`, `initiativeId`, `phase: "planning"`, and optional short `hostLabel` and `workspaceLabel` values without secrets. Keep the returned `ORUN_` reference as `runId` for the rest of the session.
  - If `start` returns a conflict error because a fresh `running` `Orchestration run` already exists for this initiative, stop and report the existing run reference, actor, and timestamps to the user. Do not pass `force: true` unless the user explicitly asked to replace the active run. A `Stale orchestration run` supersedes automatically.
  - Only you write run and sub-run updates. Do not ask subagents to call `orchestration_run`, and do not start a background heartbeat process. If a later update fails because the run is closed (for example after a `Tracker-only stop`), do not start more subagents and report that the run is closed.
- Read the bodies of the PRDs and ADRs with the **Resource Body Read** recipe in one batch. They are your source of answers when a subagent asks a question.
- Read the body of each issue that you will start, in one batch, when you plan its wave. You need its scope and acceptance criteria for the gap check.
- Run the **Next Work** recipe with `limit` 20 and `waves` set to `true`. Its `available` list is the authority for what can start now. Its `blocked` list names what waits. Its `waves` list is the order of work that the blocker links allow.

### 2. Plan the order

Make a plan in your reply. Keep it short: waves of issues, and the reason for each order.

The tool does the mechanical part. The `waves` of **Next Work** already order the issues by their blocker links and by the rule that a parent waits for its sub-issues. Do not derive this order again. Use the waves as given. Your judgment is only about the code: which issues of one wave can safely run at the same time.

- Issues in different waves run in sequence. A later wave starts only after its blockers close.
- An issue in `unplaced` waits for a blocker outside this initiative, or is in a blocker cycle. Do not start it. Put it in the final report as a question for the user.
- Two issues of the same wave can run in parallel only when all of these are true:
  - Their scopes touch different files and different areas of the code.
  - They do not share a resource that breaks when two runs use it at the same time (the same database, port, generated file or test fixture).
- When you are not sure that two issues are independent, run them in sequence. A wrong parallel run costs more than a slow sequence.
- Run at most four subagents at the same time.
- An issue with work mode HITL has a part that only a person can do, such as a visual review in a real browser. Build and verify only its automated part with a subagent. Do not claim the human part. Leave the issue `in-progress`, and list the human steps in the final report.

Refresh the plan when a subagent finishes. Run **Next Work** again with `waves` and use its result as the authority. Do not rely on the earlier list. Do not wait for a whole wave to finish: when an issue closes, start every issue that it released and that is now safe to run. When the active wave number or phase changes, call `orchestration_run` with `action: "update"`, `runId`, `phase`, `currentWave`, and a short `summary`.

### 3. Start the subagents

Before you start a wave, call `orchestration_run` with `action: "update"`, `runId`, `phase: "executing"`, `currentWave`, and a short `summary`. For each issue that you start, call `orchestration_run` with `action: "subrun_start"`, `runId`, `role: "builder"`, `issueId`, `wave`, and a short `summary`. Keep each returned `OSUB_` reference as `subRunId`.

Start one subagent for each issue with the subagent tool of the host. Start the subagents of one parallel wave in the same step. Every subagent works in the same working tree, so tell each one to touch only its own scope and to leave the changes of the others alone.

The subagent must use the `start-work` skill. The skill then hands the build to `tdd`, or to `implement` when the change has no fast test seam. Choose the way that the host allows, in this order:

1. The subagent can start skills: tell it to start `start-work` with the issue.
2. The subagent cannot start skills but can retrieve instructions: tell it to call `run_code_read` once with `Promise.all` on `logbook.instructions.retrieve` for the keys `skill/start-work`, `skill/tdd`, `skill/implement`, and `skill/next-work` (or `alog tool instruction_retrieve` only when MCP is not available), and to follow `skill/start-work`.
3. The subagent can do neither: retrieve those four documents yourself, read them completely, and put their full text in the first prompt of the subagent.

Write the prompt of each subagent so that it holds everything the subagent needs. A subagent does not see this conversation. Include:

- The issue reference, its title, and the initiative reference.
- The short summary of the PRD parts, the ADRs and the decisions that constrain this issue, and the issue scope in your own words.
- The instruction to use the **Entity Read**, **Relation Query** and **Context Read** recipes for the issue, and to read the `planEntries` that the issue links.
- The rules that replace the questions in `start-work`:
  - The issue is chosen and confirmed. Do not select another issue. Do not run `next-work`.
  - Build only this issue. Do not ask whether to continue, and do not start another issue.
  - You cannot ask the user. If you need information that the issue, the PRD, the ADRs, the context and the code do not give, or you meet a hard-to-reverse design choice, do not decide it. Stop and return it as a question.
  - Do not commit, push, or change the issue status (the orchestrator sets it after the gap check), and do not change files outside the scope of the issue. Run only the focused validation of your area. Do not revert the work of others.
- The report to return. Use exactly these headings, in this order, and write `none` under a heading that is empty: `Built`, `Criteria met` (each criterion, with the proof), `Criteria not met` (each criterion, with the reason), `Open questions`, `Files changed`, `Validation` (the command and its result).

If the host does not let the subagent start its own review subagent (the `tdd` and `implement` skills start one read-only reviewer), tell the subagent to say so in its report. Then tell the gap checker of step 4 to run that review as well.

When a builder subagent returns, call `orchestration_run` with `action: "subrun_finish"`, `runId`, `subRunId`, `status` (`completed`, `blocked`, `failed`, or `cancelled`), and a short `summary`.

### 4. Check every finished issue for gaps

When a subagent finishes, do not trust its report, and do not check the work in your own context. Call `orchestration_run` with `action: "update"`, `runId`, `phase: "gap-check"`, `currentWave`, and a short `summary`. Then call `orchestration_run` with `action: "subrun_start"`, `runId`, `role: "gap-checker"`, `issueId`, `wave`, and a short `summary`, and start a **gap checker**: a new, read-only subagent for each finished issue. A checker that did not build the work has no reason to believe the report, and your context stays small.

Write the prompt of the checker so that it holds everything it needs. It does not see this conversation. Include:

- The issue reference and the initiative reference. Tell it to read the issue with the **Entity Body Read** recipe, and the user stories that the issue `fixes` with the **Relation Query** recipe.
- The report of the builder, as a claim to test and not as a fact.
- The rules: change no file, do not commit, do not change the tracker. Look at the real changes (the changed files and the tests). Run the focused validation of the area again. Try to prove that a criterion is missing. When it cannot tell, it reports the criterion as a gap.
- The report to return. Use exactly these headings, in this order, and write `none` under a heading that is empty: `Criteria checked` (each acceptance criterion and promised behavior, marked `met` or `gap`, with the proof you saw), `Gaps` (each gap: the criterion, what is wrong, how it was seen), `Out of scope` (problems outside the issue), `Validation run` (the command and its result).

When the gap checker returns, call `orchestration_run` with `action: "subrun_finish"`, `runId`, `subRunId`, `status` (`completed`, `blocked`, `failed`, or `cancelled`), and a short `summary`.

Then use the result:

1. A **gap** is a promised behavior or criterion of this issue that is missing, wrong, untested, or that breaks an earlier part of the initiative. Read the `Gaps` heading of the checker. You can look at a claim of the checker yourself when it is doubtful, but do not redo the whole check.
2. Run the wider test suite after a wave, when no subagent is running.
3. Check the tracker with the **Entity Read** recipe. Set the status with the **Entity State And Structure** recipe when it does not match the real state. Never mark an issue `done` while a gap is open.

If there are no gaps, the issue is closed. Go to step 6.

If there are gaps, send them back. Update the run to `phase: "executing"` and record a new `builder` `subrun_start` and `subrun_finish` for the repair round. Prefer the same builder subagent, so that it keeps its context. If the host cannot continue a finished subagent, start a new one with the full brief and the exact list of gaps. Each gap in the list names the criterion, what is wrong, and how it was seen. When the builder returns, start a new checker and record its `gap-checker` sub-run. Repeat until no gap is left.

Only gaps in the scope of this issue are yours to close. If you find a problem outside the scope, do not fix it and do not widen the issue. Write it as an issue comment with the **Issue Comment Write** recipe, and list it in your final report.

A gap that stays open after three rounds is a sign that information is missing. Before the third round, change the approach: give the subagent a different brief or use a new subagent. If the gap still stays open, treat it as a decision gate (step 5).

### 5. Handle questions and decision gates

When a subagent returns a question, first try to answer it yourself from the PRDs, the ADRs, the context, the Plan entries and the code. If those sources answer it, send the answer back and say where it came from.

If they do not answer it, or the answer would be a new, hard-to-reverse design decision, you do not have the information. Do not guess.

- Mark the branch as waiting: the issue and every issue that depends on it. Leave the tracker accurate.
- Do not start new work in that branch. Let the running subagents of other branches finish.
- Go on with every branch that does not depend on the question.
- When no branch can go on, stop. Call `orchestration_run` with `action: "finish"`, `runId`, `status: "blocked"`, `endedBy: "orchestrator"`, a short `stopReason`, and a short `summary`. Send one message to the user with all open questions. For each question, give the issue, what is missing, the options that you see, and your recommendation. Offer `/agent-logbook grill-with-docs` for a decision that needs a real design talk. Offer `/agent-logbook handoff` so that the next session can start cleanly.

### 6. Loop and finish

After each closed issue, refresh the plan (step 2) and start the next issues that can run. Keep going until **Next Work** reports that the work is complete, or that all remaining issues wait on a question for the user. Then go to step 7 when the work is complete, or to the report in step 8 when it is not. If only `unplaced` issues remain and you did not finish the run in step 5, close the run with `action: "finish"`, `runId`, `status: "blocked"`, `endedBy: "orchestrator"`, `stopReason`, and `summary` before you report.

### 7. Check the whole initiative

Before you report, when **Next Work** says that the work is complete, call `orchestration_run` with `action: "update"`, `runId`, `phase: "completeness-check"`, and a short `summary`. Call `orchestration_run` with `action: "subrun_start"`, `runId`, `role: "completeness-checker"`, and a short `summary`, then start one **completeness checker**: a new, read-only subagent. The gap check of step 4 looks at one issue at a time. It cannot see what no issue covers. The completeness checker looks at the whole.

Write its prompt in the same way as in step 4. Include the initiative reference, and tell it to read every PRD and user story of the initiative and the list of done issues, with the **Initiative Read** and **Resource Body Read** recipes. Tell it to change no file and not to change the tracker. It returns these headings, in this order, with `none` under an empty heading: `Stories covered` (each user story and the issues that fix it), `Stories not covered or only partly covered` (each, with what is missing), `Behaviors of the PRDs that no issue builds`, and `Conflicts between done issues`.

When the completeness checker returns, call `orchestration_run` with `action: "subrun_finish"`, `runId`, `subRunId`, `status` (`completed`, `blocked`, `failed`, or `cancelled`), and a short `summary`.

Do not start new work from its result, and do not widen an issue. Put what it finds in the final report as proposed follow-up issues. Offer `/agent-logbook to-issues` for them. If it finds nothing, say so in the report.

When the work is not complete because some branches wait on the user, skip this step. Run it in the session that finishes the initiative.

### 8. Report

Before you send the final report, close the run if it is still `running`: call `orchestration_run` with `action: "finish"`, `runId`, `status: "completed"`, `endedBy: "orchestrator"`, and a short `summary`.

When you stop, report:

- The `Orchestration run` reference (`ORUN_...`) and final status.
- The issues that are done, with one line for each.
- The issues that are still open or blocked, and why.
- The gaps that you closed, and the out-of-scope problems that you recorded.
- The result of the completeness check: stories or behaviors that no issue covers, as proposed follow-up issues.
- The open questions for the user, if any, and the issues in `unplaced`.
- The validation that you ran.

Make sure the tracker matches this report.
