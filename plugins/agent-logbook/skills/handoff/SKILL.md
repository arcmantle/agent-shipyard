---
name: handoff
description: Compact the current conversation into a handoff document for another agent to pick up, anchored to the active agent-logbook records.
argument-hint: What will the next session be used for?
---

This file is the loader for the `handoff` skill.

Before you use this skill, call the agent-logbook MCP tool `instruction_retrieve` with these arguments:

```json
{
  "key": "skill/handoff"
}
```

The first text block contains JSON metadata. A small document is the second text block, as Markdown. A large document is a file: the metadata has `file.path`. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not use shell commands or other local files to retrieve these instructions.

If the tool is unavailable or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
