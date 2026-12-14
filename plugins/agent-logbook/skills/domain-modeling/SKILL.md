---
name: domain-modeling
description: Builds and sharpens the tracked domain model. It resolves terms, tests boundaries with real scenarios, checks the model against the code, and records glossary terms and architecture decisions. Use it when the user wants to define domain language, refine a model, record an ADR, or when another skill needs active domain modeling.
---

This file is the loader for the `domain-modeling` skill.

Before you use this skill, retrieve its instructions. Call the com.arcmantle.shipyard/agent-logbook MCP tool `instruction_retrieve`, or run `alog tool instruction_retrieve '<arguments>'`. Both take the same arguments and give the same result. The arguments are:

```json
{
  "request": {
    "requests": [
      {
        "key": "skill/domain-modeling"
      }
    ]
  }
}
```

The result is JSON with `results`: one item for each key. The item has `ok`, and `result` with the `version`. A small document is in `text` as Markdown. A large document is a file: `result.file.path` names it. If `ok` is false, `error` tells why. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not read other local files to retrieve these instructions.

If neither way works, or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
