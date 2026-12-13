# Handoff: what the herdr initiative-runner taught us, and what agent-helm should do with it

Written 2026-11-20 from the session that built and live-tested the herdr `initiative-runner` plugin
(`/Users/roen/Developer/Personal/herdr-plugins/initiative-runner`). The runner is a working, tested
prototype of the idea behind agent-helm: **a supervising agent reads the final output of a chat once it
stops, and decides what it needs.** Everything below is what we learned by running it against real
initiatives. Treat the runner as a reference implementation, not as the thing to extend.

Not everything here was verified live. Each section says which parts were.

---

## 1. What the runner is

A headless Node CLI (`herdr-runner`) plus a herdr GUI panel. It runs the issues of an agent-issues
initiative in parallel agent workers.

- One git worktree and one branch per issue. Finished issues merge into `herdr/initiative/<INIT>`.
- The loop keeps no state of its own. Its only memory is a run file, `.git/herdr-runner/<INIT>.json`.
  Resume works by reading that file, checking the live terminals, and carrying on.
- It does not understand code and does not coordinate with AI. It only sees terminal status (through
  herdr's `hc`), the tracker's issue status, and git state. The agents mark issues done themselves.
- The one AI part is the **reviewer** (`src/review.js`): a tool-less `claude -p --model haiku` call that
  reads the end of a finished worker's terminal and answers `complete` or `gaps`.

Issue states: `pending, starting, running, blocked, stopping, resolving, merging, merge-conflict,
failed, done`. Extra fields: `merged`, `note`, `worker.autoResolve`.

The loop, per pass:
1. Check every active issue and act on what the worker shows (gone: finish; blocked: needs input;
   turn ended and tracker says done: review, then stop and merge; merge conflict: resolve).
2. Hold back new work while any issue is in conflict, resolving, or waiting for an answer.
3. Start new issues up to the parallel limit, earliest step first.
4. Sleep until herdr reports news (`hc wait`, 30 s at most), then repeat.

---

## 2. The idea for agent-helm, in the runner's terms

Split the system in three layers. Only the first is specific to a host.

| Layer | Job | In the runner |
|---|---|---|
| Harness adapter | start a chat, stop it, tell us when it stopped, give us the final text and the person's replies | `src/herdr.js` (wraps `hc`) |
| Supervisor | text + replies in, a verdict out | `src/review.js` |
| Orchestrator | act on verdicts, schedule, persist state | `src/launcher.js`, `src/run-state.js` |

The supervisor needs only two things from a harness: **a signal that the chat stopped, and the final
text.** It does not need live status or screen scraping. That lowers the bar for what a harness must
provide, and it is why a VS Code or headless harness is feasible.

---

## 3. Supervisor design lessons (verified live)

1. **Give the supervisor the conversation, not only the last message.** Our reviewer first read the
   final text alone. After the person said "this is fine" about a gap, the reviewer still saw the old
   gap in its 6000-character tail and flagged it again. The prompt now says the terminal may hold the
   person's replies and that only the latest state counts: a gap the person accepted and the agent
   acknowledged is not a gap; a gap still open after the person's last reply is. Tested directly on a
   real terminal (`ISS_0MMS…`), which it called `complete`.
2. **The verdict vocabulary needs to be richer than `complete` / `gaps`.** We already hit these cases:
   - complete
   - reported a gap (did the job, but said it could not do or verify something)
   - needs an answer (a question to the person)
   - finished with nothing to commit (a question or decision issue; nothing to merge)
   - failed
   Settle the vocabulary early. We folded "gaps" into the "needs input" state, and that blurred two
   different things.
3. **Verdict is separate from policy.** The reviewer only returns a verdict. The loop decides whether to
   hold, merge, or stop. That is what let us change the policy (one hold, re-review on resume) without
   touching the reviewer. Keep it that way.
4. **Fail open.** An unreadable verdict or a failed call counts as complete. Otherwise one flaky call
   stalls a whole run.
5. **Cache verdicts per text.** An idle terminal is looked at many times; do not pay for each look.
6. **A supervisor that restarts has no memory.** We lost the runner process and its replacement started
   blank. Design so that a fresh supervisor re-reads the chat and reaches the same conclusion. Persist
   what was held and why. (Our Resume now re-reviews the last message of every held worker. We first
   tried "trust that the person answered and merge", and you told us that was wrong: it must re-read
   and check whether more answers are really needed.)
7. **One hold per issue while a runner is alive.** After a worker was held and the person replies (the
   terminal text changes), the issue goes into an `answered` set and is not reviewed again by that
   process. This stops the nagging loop. On resume the set is empty, so the first review is fresh.
8. **Where the reviewer was not tested live:** the one-hold rule, the kept-worktree note, and the
   reviewer inside a real run. Only real terminal text was run through the reviewer directly.
9. **Open question we did not settle:** whether deferred items (for example "production nuget.org check
   later") should count as gaps. The reviewer called such a message `complete`.
10. **Known limits:** a worker that dies before it can be reviewed is not reviewed. The reviewer is
    always Claude Haiku; Copilot flags were not verified.

---

## 4. Harness and observation lessons

- **Screen text is a weak input.** The runner reads the terminal with `hc read` (JSON
  `{complete, how, text}`). A message can be cut off, include UI noise, or mix in earlier turns.
- **Claude Code writes structured transcripts.** `~/.claude/projects/<folder-path-with-slashes-as-dashes>/<session-id>.jsonl`,
  one JSON object per line, with messages, replies, tool calls and results. The record shape was **not
  inspected** in this session; check a real file before designing around it.
- **A Stop hook gives the stop signal.** Claude Code can run a command each time the agent stops, and
  the hook receives the transcript path. Not tried here. It fires on "stopped", not "finished", so the
  supervisor still decides which it was.
- **Headless runs expose everything.** `claude -p --output-format stream-json` streams every event.
  The reviewer already uses `claude -p ... --output-format json` successfully.
- **Copilot** keeps chat logs too, but the paths and formats were **not confirmed** in this session
  (I believe VS Code stores sessions as JSON under workspace storage, and the Copilot CLI writes a
  per-session log under `~/.copilot`). Verify before relying on it.
- **VS Code built-in chat is mostly locked.** A stable extension can register a chat participant or a
  tool (`vscode.chat.createChatParticipant`, `vscode.lm.registerTool`) and call a model directly
  (`vscode.lm.selectChatModels` + `sendRequest`). A documented way to start an agent-mode session and
  read it back was **not found** (two searches, no API reference read). `registerChatSessionItemProvider`
  exists only as a proposed API. `workbench.action.chat.open` is untested. A third-party project,
  `copilot-task-delegate`, claims to create Copilot chat sessions programmatically; not examined.
  Recommended first spike: call `executeCommand("workbench.action.chat.open", {...})` in a throwaway
  extension and see what it returns and whether the result is readable.
- **What herdr gave us that VS Code does not:** `hc` reports each terminal's state (working, blocked,
  idle) and its screen text as an API. "Needs input" detection depends on herdr recognising agents.

---

## 5. Orchestration lessons (verified live unless noted)

- **The run file is the whole design.** Persisted state is what makes Resume safe. It is also why a
  dead runner leaves the UI showing stale state: the panel showed "needs input" for hours after the
  runner died. Show "runner stopped" when issues look live but no runner is. (Offered, not built.)
- **Why the runner stopped:** unknown. There is no time limit in the code. No process, no control
  socket, no log was left. Suspects: its pane was closed, herdr restarted, the ⌘⇧R reload switched
  layouts and swapped the runner's pane out, the Mac slept. **Give the runner a log file.**
- **Gates.** No new issue starts while any issue is `merge-conflict`, `resolving` or `blocked`, or any
  input request is pending. Earlier we let new issues start during a conflict and a pending question,
  and you objected. Later steps are not strictly held back by earlier ones; only the ordering changed
  (earliest step first, then most unblocks).
- **Conflicts are a state, not a failure.** Do not call a merge conflict "failed". Auto-resolve
  (default on): a conflict starts a resolver agent once per issue; custom `--worker-command` runs do
  not auto-resolve. Not verified live.
- **Git does the isolation.** Worktree and branch per issue; conflicts surface only at merge time.
- **Done without commits.** A question or decision issue completes with nothing to merge: the branch is
  untouched (reflog of at most one entry). A dirty worktree makes it fail.
- **Kept worktrees must explain themselves.** A worktree with leftovers was kept silently, which
  confused you. Now each finished issue records a `note`: either "Not merged: uncommitted changes in N
  files (…)" or "…only N ignored files (build output, for example). Nothing to merge." Ignored build
  output was the real case; nothing was lost. Real uncommitted changes are counted in the summary line.
  Worktrees with leftovers are never deleted.
- **Card state must follow the worker, not only the tracker.** After a held worker got a follow-up and
  started working again, the card said DONE because the tracker had the issue done. Fixed: a saved
  `running` state with a worker that is actually `working` shows as running.
- **Run summary counts what the user needs:** running, needs input (with which issue), resolving, idle,
  unmerged, conflicts, failed. A worker only counts as running if it is working.
- **Needs-input must say which issue.** A bare "1 needs input" was useless. Each held issue now has a
  card with its reason and a button that opens its terminal.
- **Not-a-repository folders** are an empty state with a placeholder, not an error.
- **Tracker details used:** `agent-issues list <kind> [--parent id] --json`, `show <INIT> --json`,
  `create <kind> --title --parent --status --body-file -`.

---

## 6. What to do in the next implementation (agent-helm)

In order. Each step is small enough to verify before the next.

1. **Spike the harness question first.** Run one issue headless with `claude -p` and see whether
   blocked, finished, and waiting-for-answer can be told apart reliably from the output alone. Look at a
   real `.jsonl` transcript and at a Stop hook's input. This answers most of the feasibility question
   before any UI work.
2. **Define the three interfaces.** Harness adapter (`start`, `stop`, `onStopped`, `finalText`,
   `replies`), supervisor (`review(conversation) -> verdict`), orchestrator state. Mock the adapter in
   tests, as the runner's tests mock `hc`.
3. **Fix the verdict vocabulary** (section 3, item 2) before writing the supervisor prompt.
4. **Feed the supervisor the transcript**, with the person's replies and the rule "only the latest state
   counts". Prefer transcript records over screen text.
5. **Persist holds and their reasons**, and make a restarted supervisor re-review rather than trust.
6. **Write a log file from day one,** and show a "supervisor stopped" state in the UI.
7. **Reuse from the runner, copy rather than depend:** `src/review.js` (prompt, ANSI stripping, tail
   cap, fail-open, verdict parsing), the hold and one-hold rules from `src/launcher.js`, the run-state
   file format and its validation (`src/run-state.js`), the panel's pure helpers in `mod/model.js`.
8. **Decide the UI host separately.** The herdr panel is gpui; a VS Code panel would be a webview. The
   logic in `mod/model.js` carries over; the rendering does not.

---

## 7. Process notes from this session

- Rules in force: agent-issues records, TDD, an independent read-only review, a worktree per change,
  fast-forward merges to `main`. In practice the later changes went straight to `main`.
- Test harness: `test-support/mod-view-harness.js` stubs the herdr UI; scenarios run through
  `process.argv[2]` and are wrapped by `test/mod-view.test.js`. Suite size at the end: 267 tests, all
  passing (`npm test` in the runner folder; `node --test` with a directory argument fails).
- **Unpushed commits.** `main` has many commits after `792b581` that were never pushed; the last
  push failed with "Repository not found". The latest are `e85cfd8` (resume reviews again),
  `5e4aed6` (superseded by `e85cfd8`), `67d7ecc` (placeholder outside a repo), `36ad343` (card shows
  running on a follow-up).
- Untracked `report.20261114.213023.53133.0.001.json` (a Node crash dump) was never committed.
- **A stale runner keeps the old code.** Resuming needs Stop runner, then Resume, to pick up new code.
- **Unanswered offers:** set `ISS_2CGT…`'s saved state to `merging` so Resume finishes it; make the
  step card chip say idle or finished for a finished-but-unmerged worker; count deferred items as gaps in
  the reviewer prompt; a "runner stopped" state in the panel; add a README line that Resume re-reviews.
- A logbook initiative `INIT_5P6P69S6ZB9GZSGX7T3AQBZTZ8` (draft, under the "logbook" epic) tracks
  making the scheduler prioritise earlier steps over unblock count. Logbook is migrating to .NET, so
  that waits.
