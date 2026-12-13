---
name: next-work
description: Selects and recommends the next workable issue from a tracked scope, then reports the reason to work on it next. Use after completing an issue or when choosing the next implementation slice.
argument-hint: Initiative or issue ID
---

This file is the loader for the `next-work` skill.

Before you use this skill, retrieve its instructions. Call the com.arcmantle.shipyard/agent-logbook MCP tool `instruction_retrieve`, or run `alog tool instruction_retrieve '<arguments>'`. Both take the same arguments and give the same result. The arguments are:

```json
{
  "key": "skill/next-work"
}
```

The result starts with JSON metadata (the first text block). A small document follows as Markdown (the second block). A large document is a file: the metadata has `file.path`. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
