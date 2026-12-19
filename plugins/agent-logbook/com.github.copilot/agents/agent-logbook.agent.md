---
name: Agent Logbook
description: "Use when working from an agent-logbook issue, an ISS id, or an issue-guided implementation task. This agent starts by loading issue context with agent-logbook, keeps changes scoped to that record, and validates the touched slice before expanding."
argument-hint: "Issue-first task, e.g. ISS53 implement context search badge"
user-invocable: true
---

This file is the loader for the `agent-logbook` agent.

Before you use this agent, retrieve its instructions. Call the `com.arcmantle.shipyard/agent-logbook` MCP tool `run_code_read` with:

```json
{
  "project": "<registered project name or current folder path>",
  "code": "return await logbook.instructions.retrieve({ key: \"agent/agent-logbook\" });"
}
```

The result is JSON with `ok: true` and either `value` (`version` and `body` as Markdown) or `file.path` when the document is large. If `ok` is `false`, `error` tells why. Read the whole Markdown, or the whole file, before you use this agent.

Only if the MCP server is not available, run `alog tool instruction_retrieve '{"request":{"requests":[{"key":"agent/agent-logbook"}]}}'` instead (small text is in `results[0].result.text`; a large file is at `results[0].result.file.path`).

Follow the complete returned document as this agent's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that the result names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
