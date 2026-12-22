---
applyTo: "**/*.cs"
description: "Mandatory file, folder, and namespace layout rules for C# projects in this repository (Feature Folders with Screaming Architecture)."
---

# C# File and Folder Structure

All C# projects in this repository MUST use a **Feature Folder layout following Screaming Architecture**.

## Rules

1. **Group by domain capability, not technical layer.**
   - Top-level folders MUST represent business capabilities (for example: `Apps/`, `Events/`, `ExternalApi/`, `Flows/`, `GitHub/`, `Images/`, `Local/`, `Models/`, `Plugins/`, `Projects/`, `Registries/`, `Runs/`, `Teams/`, `Themes/`).
   - Do NOT create top-level technical layer folders such as `Endpoints/`, `Stores/`, `Services/`, `Models/` (as a generic DTO bucket), or `Helpers/`.
   - Keep endpoints, stores, validators, secret protectors, and domain logic for a capability together in that capability's folder.

2. **Keep the project root clean.**
   - Only the application entry point (`Program.cs`) belongs at the project root.
   - Do NOT add new feature `.cs` files to a project root.

3. **Keep shared plumbing small.**
   - Place truly cross-cutting plumbing (such as database bootstrap, host wiring, or bus startup) in `Infrastructure/`.

4. **Nest sub-features when a feature grows large.**
   - Keep nesting shallow (one to two levels deep), using domain sub-capabilities (for example: `Runs/Artifacts/`, `Runs/Hosts/`, `Runs/Reporting/`, `Runs/Saga/`, `Runs/Steps/`, `Runs/Tokens/`).

5. **Co-locate `partial` declarations.**
   - All `partial` parts of the same type MUST live in the same folder and namespace.

6. **Align namespaces with folders.**
   - Every `.cs` file (except top-level `Program.cs`) MUST use a file-scoped `namespace` that matches its folder path relative to the project root (for example: `namespace Quartermaster.Conductor.Runs.Saga;`).

7. **Mirror the layout in test projects.**
   - Companion test projects MUST mirror the source project's feature folders and namespace hierarchy (for example: `Runs/Saga/RunSagaTests.cs` in `namespace Quartermaster.Conductor.Tests.Runs.Saga;`).
