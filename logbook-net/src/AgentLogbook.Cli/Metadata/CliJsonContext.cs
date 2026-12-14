using System.Text.Json.Serialization;

namespace AgentLogbook.Cli.Metadata;

/// <summary>
/// The generated JSON metadata of the types that the commands print or read. The native client has no reflection-based JSON.
/// The names, the null handling and the encoder come from the options that use this context (see <see cref="CliJson"/>).
/// </summary>
[JsonSerializable(typeof(AgentLogbook.Cli.Auth.AuthListEntry))]
[JsonSerializable(typeof(AgentLogbook.Cli.Auth.AuthListOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Auth.AuthLoginOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Auth.AuthLogoutOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Cloud.CloudMigrateOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Entities.CurrentTenantOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Entities.DeleteTenantOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Entities.ListTenantsOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Entities.SqlOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.ArchiveDocument))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.ArchiveManifest))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.DirectoryExportResult))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.ExportOutput), TypeInfoPropertyName = "ExportExportOutput")]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.ImportOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.InitiativeMarkdownExport))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.ProjectArchiveContent))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.ProjectArchiveWriteResult))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.SingleFileExport))]
[JsonSerializable(typeof(AgentLogbook.Cli.Export.SingleFileExportToFile))]
[JsonSerializable(typeof(AgentLogbook.Cli.Host.HostOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Init.InitCommand.InitOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Kanban.KanbanServerInfo))]
[JsonSerializable(typeof(AgentLogbook.Cli.Kanban.StopKanbanServerResult))]
[JsonSerializable(typeof(AgentLogbook.Cli.Metadata.CapabilitiesPayload))]
[JsonSerializable(typeof(AgentLogbook.Cli.Metadata.CommandSummary))]
[JsonSerializable(typeof(AgentLogbook.Cli.Metadata.HelpPayload))]
[JsonSerializable(typeof(AgentLogbook.Cli.Migrate.LegacyImportOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Plugin.PluginExportCommand.ExportOutput), TypeInfoPropertyName = "PluginPluginExportCommandExportOutput")]
[JsonSerializable(typeof(AgentLogbook.Cli.Plugin.PluginInstallCommand.PluginInstallOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.ProjectIdentity.ProjectAddOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.ProjectIdentity.ProjectListOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.ProjectIdentity.ProjectRemoveOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.ProjectIdentity.ProjectBlockOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.ProjectIdentity.ProjectView))]
[JsonSerializable(typeof(AgentLogbook.Cli.ProjectIdentity.ProjectFolderView))]
[JsonSerializable(typeof(AgentLogbook.Cli.Settings.SettingsGetOutput))]
[JsonSerializable(typeof(AgentLogbook.Cli.Settings.SettingView))]
[JsonSerializable(typeof(AgentLogbook.Cli.Storage.CliStore.ErrorOutput))]
[JsonSerializable(typeof(List<System.Text.Json.JsonElement>))]
[JsonSerializable(typeof(IReadOnlyList<System.Text.Json.JsonElement>))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
