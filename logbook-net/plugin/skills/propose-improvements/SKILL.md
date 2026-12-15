---
name: propose-improvements
description: Send your local changes of skills, agents and fragments to the upstream repository as a pull request. Use it when the user wants to share a skill improvement, and only when a local change exists.
argument-hint: Which local change do you want to share? Leave empty for all.
---

<!-- include:fragment/agent-logbook-language -->
<!-- include:fragment/agent-logbook-operating-contract -->

Turn local edits of instructions into a pull request against the upstream repository. This skill is for a user who changed a skill, an agent or a fragment on this machine. The tool `alog instruction propose` does the git and GitHub work. Your work is to judge, to ask, and to explain.

Open a pull request only after the user confirmed the diff and the reason in this conversation. A pull request is public. Do not run the command with `--yes` on your own judgment.

## Process

1. **Look for local changes.** Run `alog instruction propose` with no option. It sends nothing. It prints the changed instructions, the skipped ones with the reason, and the diff.
   - If it says that there is no local change, tell the user that there is nothing to propose and stop. Do not create a change to have something to send.
   - If the user named a skill, add `--key <key>` for it. Repeat `--key` for each key.
2. **Read the diff and judge each change.** Sort the changes:
   - **General improvement.** The change makes the instruction clearer, more correct or more complete for any user.
   - **Personal or project text.** The change holds a name, a path, a company or project term, a secret, or a preference that only this user has. Do not send it. Show it to the user and say why.
   - **Not an improvement.** The change only moves text, or it removes a rule without a reason. Name it to the user and ask if it is intended.
3. **Find the reason.** For each general improvement, write one sentence: what was wrong or missing, and what the change does. Use the conversation and the diff. If you cannot tell why the user made a change, ask the user. Do not invent a reason.
4. **Ask the user to confirm.** Ask in plain text, not with a question tool. Show:
   - the keys that you will send, and the keys that you will not send, with the reason;
   - the reason text for the pull request;
   - the repository that receives it (default `arcmantle/agent-shipyard`; the user can name another with `--repo`).
   Wait for the answer. If the user changes the list or the reason, change your command to match.
5. **Open the pull request.** Run `alog instruction propose --key <key> ... --reason "<reason>" --yes` with the confirmed keys. Without push access, the tool pushes to the fork of the user.
6. **Report.** Give the pull request address. List each item that the tool skipped and its reason.
   - An item that upstream changed after the base version of the user is skipped. Tell the user to reset that item, apply the change again on the new default, and propose again. Do not overwrite upstream text.
   - If `git` or `gh` fails, show the error line and the step that failed. Do not try to repair the login or the git configuration yourself.

## Rules

- Send only what the user confirmed.
- Never put secrets, tokens, personal data or private project names in the reason or in the sent text. If the diff holds one, stop and tell the user.
- One pull request holds the changes of one confirmed list. For unrelated improvements, ask the user if they want separate pull requests, and run the command once for each group of keys.
- Do not edit the plugin files in a clone by hand. The tool regenerates `plugins/agent-logbook` with the plugin export.
