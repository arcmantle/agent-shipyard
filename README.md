# Agent Shipyard

**Tools for people and AI coding agents to track work and inspect code.**

[Logbook](logbook-net/README.md) | [Wayfinder](wayfinder-net/README.md) | [Helm](helm/README.md)

## Project Map

```mermaid
flowchart TB
    shipyard["Agent Shipyard"]
    shipyard --> logbook["Logbook<br/>Work tracking"]
    shipyard --> wayfinder["Wayfinder<br/>Code graphs"]
    shipyard --> helm["Helm<br/>Planned"]
    logbook --> plugins["plugins<br/>Agent plugin"]
    logbook --> infra["infra<br/>Azure Terraform"]

    classDef root fill:#16352e,color:#ffffff,stroke:#16352e
    classDef tracker fill:#e1f4eb,color:#16352e,stroke:#36866b
    classDef codeGraph fill:#e3efff,color:#16345b,stroke:#4778ae
    classDef planned fill:#fff1cd,color:#594413,stroke:#b38a28,stroke-dasharray:5 5
    classDef support fill:#f1f1f1,color:#333333,stroke:#999999
    class shipyard root
    class logbook tracker
    class wayfinder codeGraph
    class helm planned
    class plugins,infra support
```

## Projects

| Project | Purpose | Location |
| --- | --- | --- |
| **Logbook** | Track requirements, decisions, issues, and project terms through the `alog` command, a browser view, and an MCP server. Written in .NET, with PostgreSQL storage. | [logbook-net/](logbook-net/) |
| **Wayfinder** | Build and query a local code graph with source evidence. Written in .NET (NativeAOT), with SQLite and PostgreSQL storage. | [wayfinder-net/](wayfinder-net/) |
| **Helm** | Reserved for the Helm project. Implementation has not started in this folder. | [helm/](helm/) |

## Repository Structure

```text
.
|-- logbook-net/            Logbook: .NET source, tests, web client, and documentation
|-- plugins/agent-logbook/  Agent plugin for Logbook: skills, agents, hooks, and MCP settings
|-- infra/                  Terraform for a Logbook backend on Azure
|-- wayfinder-net/          Wayfinder: .NET source, native libraries, tests, and documentation
|-- helm/                   Helm project placeholder
|-- design-explorations/    UI prototypes and design experiments
`-- .github/workflows/      Product-specific CI and release workflows
```

Each product owns its build tools, dependencies, and documentation. Run commands
from the product folder. See the project READMEs for setup and development steps.

## Automation

| Workflow | Runs For |
| --- | --- |
| [Logbook CI](.github/workflows/logbook-net-ci.yml) | Logbook changes. It builds and tests, and never publishes or deploys. |
| [Logbook API types](.github/workflows/logbook-net-api-types.yml) | Checks that the committed TypeScript types match the OpenAPI document of the .NET API. |
| [Logbook site assets](.github/workflows/logbook-net-site-assets.yml) | Checks that the committed website build matches the source in `logbook-net/web/site`. |
| [Logbook image](.github/workflows/logbook-net-image.yml) | Manual run on `main` by the repository owner. It builds, tests, and publishes the API image. It never deploys. |
| [Terraform validate](.github/workflows/logbook-infra-check.yml) | Changes in `infra/` and its workflows. |
| [Terraform request update](.github/workflows/logbook-deploy.yml), [approve update](.github/workflows/logbook-deploy-approve.yml), [approve initial setup](.github/workflows/logbook-setup-approve.yml) | Manual runs that request and approve a Terraform change in the private infrastructure repository. |
| [Wayfinder CI](.github/workflows/wayfinder-net-ci.yml) | Wayfinder changes. It builds native libraries, tests, publishes NativeAOT binaries, and packs the .NET tool. |
