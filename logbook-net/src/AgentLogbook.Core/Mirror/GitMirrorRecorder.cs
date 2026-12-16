using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.Mirror;

/// <summary>A run and the note about its record. <paramref name="RecordError"/> is set when the result could not be saved for status.</summary>
public sealed record RecordedGitMirrorRun(GitMirrorResult Result, string? RecordError);

/// <summary>Runs the mirror and saves the last result for <c>alog backup git status</c>. The CLI and, later, the host scheduler use it.</summary>
public static class GitMirrorRecorder
{
	/// <summary>
	/// Runs the mirror and saves the result with its time. A run that finds the clone busy is not saved: the other run saves its own result.
	/// The save reads the settings file again, so a change that the user made during the run is kept.
	/// </summary>
	public static async Task<RecordedGitMirrorRun> RunAsync(GitMirror mirror, GitMirrorRequest request, UserSettings settings, TimeProvider clock, CancellationToken cancellationToken)
	{
		var result = await mirror.RunAsync(request, cancellationToken);
		if (result.Outcome == GitMirrorOutcome.Busy)
		{
			return new RecordedGitMirrorRun(result, null);
		}

		try
		{
			settings.WriteBackupGitLastResult(new BackupGitRunResult(clock.GetLocalNow(), result.Succeeded, result.Message));
			return new RecordedGitMirrorRun(result, null);
		}
		catch (UserSettingsException exception)
		{
			return new RecordedGitMirrorRun(result, $"The result could not be saved for status: {exception.Message}");
		}
	}
}
