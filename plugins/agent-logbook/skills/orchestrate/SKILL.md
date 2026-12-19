---
name: orchestrate
description: Act as the orchestrator of an initiative. Plan which issues run in parallel and which run in sequence, start a subagent for each issue with the start-work skill, check each result for gaps in the issue scope, and loop until the initiative is done. Stop and ask the user only when information is missing or a new decision gate appears. Use to build a planned initiative with little supervision.
argument-hint: Initiative ID to orchestrate
---

This file is the loader for the `orchestrate` skill.

Before you use this skill, retrieve its instructions. Call the `com.arcmantle.shipyard/agent-logbook` MCP tool `run_code_read` with:

```json
{
  "project": "<registered project name or current folder path>",
  "code": "return await logbook.instructions.retrieve({ key: \"skill/orchestrate\" });"
}
```

The result is JSON with `ok: true` and either `value` (`version` and `body` as Markdown) or `file.path` when the document is large. If `ok` is `false`, `error` tells why. Read the whole Markdown, or the whole file, before you use this skill.

Only if the MCP server is not available, run `alog tool instruction_retrieve '{"request":{"requests":[{"key":"skill/orchestrate"}]}}'` instead (small text is in `results[0].result.text`; a large file is at `results[0].result.file.path`).

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that the result names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
