---
name: Agent Logbook
description: "Use when working from an agent-logbook issue, an ISS id, or an issue-guided implementation task. This agent starts by loading issue context with agent-logbook, keeps changes scoped to that record, and validates the touched slice before expanding."
argument-hint: "Issue-first task, e.g. ISS53 implement context search badge"
user-invocable: true
---

This file is the loader for the `agent-logbook` agent.

Before you use this agent, call the agent-logbook MCP tool `instruction_retrieve` with these arguments:

```json
{
  "key": "agent/agent-logbook"
}
```

The first text block contains JSON metadata. A small document is the second text block, as Markdown. A large document is a file: the metadata has `file.path`. Read the whole Markdown, or the whole file, before you use this agent.

Follow the complete returned document as this agent's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not use shell commands or other local files to retrieve these instructions.

If the tool is unavailable or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
