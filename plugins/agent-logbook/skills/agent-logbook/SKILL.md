---
name: agent-logbook
description: Internal orientation guide for agents working in repos that use agent-logbook. Use when you need to understand the tracker model, MCP tool selection, or workflow before you act.
argument-hint: Which part of agent-logbook do you need to review before you continue?
---

This file is the loader for the `agent-logbook` skill.

Before you use this skill, retrieve its instructions. Call the com.arcmantle.shipyard/agent-logbook MCP tool `instruction_retrieve`, or run `alog tool instruction_retrieve '<arguments>'`. Both take the same arguments and give the same result. The arguments are:

```json
{
  "request": {
    "requests": [
      {
        "key": "skill/agent-logbook"
      }
    ]
  }
}
```

The result is JSON with `results`: one item for each key. The item has `ok`, and `result` with the `version`. A small document is in `text` as Markdown. A large document is a file: `result.file.path` names it. If `ok` is false, `error` tells why. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
