---
name: domain-modeling
description: Builds and sharpens the tracked domain model. It resolves terms, tests boundaries with real scenarios, checks the model against the code, and records glossary terms and architecture decisions. Use it when the user wants to define domain language, refine a model, record an ADR, or when another skill needs active domain modeling.
---

This file is the loader for the `domain-modeling` skill.

Before you use this skill, call the agent-logbook MCP tool `instruction_retrieve` with these arguments:

```json
{
  "key": "skill/domain-modeling"
}
```

The first text block contains JSON metadata. A small document is the second text block, as Markdown. A large document is a file: the metadata has `file.path`. Read the whole Markdown, or the whole file, before you use this skill.

Follow the complete returned document as this skill's instructions. Required fragments are already included. Do not read separate fragment files. Use a file tool only for the file that `instruction_retrieve` names. Do not use shell commands or other local files to retrieve these instructions.

If the tool is unavailable or another retrieval failure occurs, stop and report the failure. Do not continue the task. Do not use cached, bundled, or older-default instructions as a fallback.
