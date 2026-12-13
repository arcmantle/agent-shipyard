# Install and update Agent Logbook

`Arcmantle.AgentLogbook` is one .NET tool package. It gives one command: `agent-logbook`.

## Prerequisite

Install the .NET 11 SDK. The SDK includes the .NET 11 runtime that the Local API host needs. The command `agent-logbook` is a native program, so it starts without the runtime. Only `start` and `kanban` run the managed host program of the tool, and that program needs the runtime.

## Install

```sh
dotnet tool install --global Arcmantle.AgentLogbook
```

The package comes from nuget.org. You need no source configuration and no credentials.

## Update

```sh
dotnet tool update --global Arcmantle.AgentLogbook
```

## Check the installation

```sh
agent-logbook --version
```

The command prints the installed tool version.

If your shell prints `command not found`, the global tool folder is not in `PATH`. Add `~/.dotnet/tools` to `PATH`, then open a new shell and run `agent-logbook --version` again.

```sh
export PATH="$PATH:$HOME/.dotnet/tools"
```

Put that line in your shell profile to keep it.

## What the package does not include

- It has one package and one command. There is no `alb` alias.
- There is no local tool manifest. Use `--global`.
- The command is a native AOT program. The package has one native program for each operating system and processor, and `dotnet tool install` takes the one for your machine. The managed host program (the Local API host and the Kanban server) ships in the same package, in the folder `host` next to the native program.
- There is no npm binary distribution of the .NET tool.
