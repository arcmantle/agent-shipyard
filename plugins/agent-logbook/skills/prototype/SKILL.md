---
name: prototype
description: Build a throwaway prototype to answer a design question. Use when the user wants to sanity-check whether a state model or logic feels right, or explore what a UI should look like.
---

This file is the loader for the `prototype` skill.

Before you use this skill, call the agent-logbook MCP tool `instruction_retrieve` with these arguments:

```json
{
  "key": "skill/prototype"
}
```

The first text block contains JSON metadata. A small document is the second text block, as Markdown. A large document is a file: the metadata has `file.path`. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not use shell commands or other local files to retrieve these instructions.

If the tool is unavailable or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
